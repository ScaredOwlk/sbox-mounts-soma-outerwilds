using System;
using NQuat = System.Numerics.Quaternion;
using NVec3 = System.Numerics.Vector3;

namespace Soma.Maps;

/// <summary>
/// Builds an s&amp;box scene from a SOMA map. One loader is registered per .hpm, nothing is converted ahead of time.
/// </summary>
sealed class SomaMapLoader( string source ) : SceneLoader<SomaMount>
{
	// ---- Tuning. HPL3's light values don't map exactly, so adjust these by eye.
	const float LightBrightness = 0.4f;
	const float AmbientBrightness = 0.3f;

	/// <summary>
	/// HPL brightness runs 0.5 to 30 (windows, big fills) and was written for LDR accumulation; s&amp;box lights are HDR and
	/// add up much harder. Above 2 the excess counts for a quarter.
	/// </summary>
	static float Compress( float brightness ) => brightness <= 2f ? brightness : 2f + (brightness - 2f) * 0.25f;

	/// <summary>
	/// Free-standing entities (one moving body, no joints, not pinned with StaticPhysics) become physics props.
	/// Doors and drawers have joints, so they stay solid for now.
	/// </summary>
	const bool DynamicProps = true;

	/// <summary>Props start asleep, so objects resting on each other don't burst apart on load. They wake when touched.</summary>
	const bool PropsStartAsleep = true;

	const float Inch = SomaSpace.Inch;

	public override string Title => System.IO.Path.GetFileNameWithoutExtension( source ).Replace( '_', ' ' );

	// Models made here are referenced by name from the saved scene, so they have to stay alive with it.
	readonly Dictionary<string, (Model Model, bool Collides)> generated = new( StringComparer.OrdinalIgnoreCase );
	readonly Dictionary<string, List<SomaMapObject>> entityLights = new( StringComparer.OrdinalIgnoreCase );
	readonly HashSet<string> missing = new( StringComparer.OrdinalIgnoreCase );

	protected override void BuildScene()
	{
		OnSceneUnloaded();

		var map = SomaMap.Load( source, ReadText, m => Log.Warning( $"[SOMA MAP] {m}" ) );
		var world = new GameObject( true, "soma map" );

		Game.ActiveScene.NavMesh.IsEnabled = true; // SOMA NPCs need it to walk

		Try( "static objects", () => BuildStaticObjects( map, Group( world, "static objects" ) ) );
		Try( "primitives", () => BuildPrimitives( map, Group( world, "primitives" ) ) );
		Try( "detail meshes", () => BuildDetailMeshes( map, Group( world, "detail meshes" ) ) );
		Try( "decals", () => BuildDecals( map, Group( world, "decals" ) ) );
		Try( "entities", () => BuildEntities( map, Group( world, "entities" ) ) );
		Try( "lights", () => BuildLights( map, Group( world, "lights" ) ) );
		Try( "sounds", () => BuildSounds( map, Group( world, "sounds" ) ) );
		Try( "ambience", () => BuildAmbience( map, Group( world, "ambience" ) ) );
		Try( "player starts", () => BuildPlayerStarts( map, Group( world, "player starts" ) ) );
		Try( "terrain", () => BuildTerrain( map, Group( world, "terrain" ) ) );
		Try( "fog", () => BuildFog( map, world ) );

		var counts = map.Objects.GroupBy( o => o.Kind ).Select( g => $"{g.Count()} {g.Key}" );
		Log.Info( $"[SOMA MAP] {source}: {string.Join( ", ", counts )}" );
		if ( missing.Count > 0 )
			Log.Warning( $"[SOMA MAP] {missing.Count} models couldn't be placed, e.g. {string.Join( ", ", missing.Take( 8 ) )}" );
	}

	protected override void OnSceneUnloaded()
	{
		generated.Clear();
		entityLights.Clear();
		missing.Clear();
	}

	/// <summary>One broken part shouldn't lose the whole map.</summary>
	static void Try( string what, Action build )
	{
		try { build(); }
		catch ( Exception e ) { Log.Warning( $"[SOMA MAP] {what} failed: {e.GetType().Name} {e.Message}" ); }
	}

	string ReadText( string path )
	{
		var file = Host.Resolve( path );
		// Resolve falls back to matching bare names, which would hand one map another map's track.
		if ( file == null || !file.Equals( path, StringComparison.OrdinalIgnoreCase ) ) return null;

		return System.Text.Encoding.UTF8.GetString( Host.ReadBytes( file ) ).TrimStart( '\uFEFF' );
	}

	// ------------------------------------------------------------------ helpers

	static GameObject Group( GameObject parent, string name ) => new( parent, true, name );

	static Vector3 V( NVec3 v ) => new( v.X, v.Y, v.Z );
	static Rotation R( NQuat q ) => new( q.X, q.Y, q.Z, q.W );

	static GameObject Place( GameObject parent, SomaMapObject o )
	{
		var go = new GameObject( parent, true, o.Name );
		go.WorldPosition = V( SomaSpace.Position( o.Position ) );
		go.WorldRotation = R( SomaSpace.Rotation( o.Rotation ) );
		go.WorldScale = V( SomaSpace.Scale( o.Scale ) );
		return go;
	}

	static Color ReadColor( float[] c, Color fallback ) =>
		c.Length >= 3 ? new Color( c[0], c[1], c[2], c.Length > 3 ? c[3] : 1f ) : fallback;

	static Color Tint( string value ) => ReadColor( SomaMap.ParseFloats( value ), Color.White );

	// ------------------------------------------------------------------ geometry

	void BuildStaticObjects( SomaMap map, GameObject parent )
	{
		foreach ( var o in map.Of( "StaticObject" ) )
		{
			if ( o.File == null || StaticModel( o.File ) is not { } built ) continue;

			var go = Place( parent, o );
			go.Tags.Add( "world" );

			var renderer = go.AddComponent<ModelRenderer>();
			renderer.Model = built.Model;
			renderer.Tint = Tint( o.Text( "ColorMul" ) );
			if ( !o.Bool( "CastShadows", true ) ) renderer.RenderType = ModelRenderer.ShadowRenderType.Off;

			if ( built.Collides && o.Bool( "Collides", true ) ) Collide( go, built.Model );
		}
	}

	static void Collide( GameObject go, Model model )
	{
		var collider = go.AddComponent<ModelCollider>();
		collider.Model = model;
		collider.Static = true;
	}

	(Model Model, bool Collides)? StaticModel( string file )
	{
		if ( generated.TryGetValue( file, out var known ) ) return known;

		var path = Host.Resolve( file );
		if ( path == null ) { missing.Add( file ); return null; }

		try
		{
			var built = SomaModelConverter.BuildStaticObject( Host, path, $"soma/maps/{source}/{path}" );
			return generated[file] = built;
		}
		catch ( Exception e )
		{
			Log.Warning( $"[SOMA MAP] {path}: {e.Message}" );
			missing.Add( file );
			return null;
		}
	}

	/// <summary>Turn world space triangles into a model, with mesh collision if asked.</summary>
	Model MakeModel( string name, SomaMapMesh data, Material material, bool collides )
	{
		var verts = new SomaStaticVertex[data.Positions.Count];
		for ( var i = 0; i < verts.Length; i++ )
		{
			var t = data.Tangents[i];
			verts[i] = new SomaStaticVertex
			{
				Position = V( data.Positions[i] ),
				Normal = V( data.Normals[i] ),
				Tangent = new Vector4( t.X, t.Y, t.Z, data.Handedness[i] ),
				TexCoord = new Vector2( data.Uvs[i].X, data.Uvs[i].Y ),
			};
		}

		var mesh = new Mesh( material );
		mesh.CreateVertexBuffer<SomaStaticVertex>( verts.Length, verts );
		mesh.CreateIndexBuffer( data.Indices.Count, data.Indices.ToArray() );
		mesh.Bounds = BBox.FromPoints( verts.Select( v => v.Position ) );

		var builder = Model.Builder.WithName( $"soma/maps/{source}/{name}" ).AddMesh( mesh );
		if ( collides ) builder.AddCollisionMesh( verts.Select( v => v.Position ).ToList(), data.Indices.ToList() );

		var model = builder.Create();
		generated[name] = (model, collides);
		return model;
	}

	void BuildPrimitives( SomaMap map, GameObject parent )
	{
		var index = 0;
		foreach ( var o in map.Of( "Plane" ) )
		{
			var data = new SomaMapMesh();
			data.AddPlane( o );

			var collides = o.Bool( "Collides", true );
			var go = new GameObject( parent, true, o.Name );
			go.Tags.Add( "world" );

			var renderer = go.AddComponent<ModelRenderer>();
			renderer.Model = MakeModel( $"plane_{index++}", data, Host.Materials.Get( o.Text( "Material" ) ), collides );
			renderer.Tint = Tint( o.Text( "DiffuseColorMul" ) );
			if ( !o.Bool( "CastShadows", true ) ) renderer.RenderType = ModelRenderer.ShadowRenderType.Off;

			if ( collides ) Collide( go, renderer.Model );
		}
	}

	void BuildTerrain( SomaMap map, GameObject parent )
	{
		if ( map.Terrain == null ) return;

		var bytes = Host.Resolve( $"{source}_Terrain_heightmap.dds" ) is { } file ? Host.ReadBytes( file ) : null;
		var terrain = SomaMapTerrain.Load( map.Terrain, bytes );
		if ( terrain == null ) { Log.Warning( $"[SOMA MAP] {source}: terrain height map is missing or not 24 bit" ); return; }

		var ground = Host.Materials.Get( terrain.BaseMaterial );
		var cliff = Host.Materials.Get( terrain.CliffMaterial );
		var index = 0;

		foreach ( var chunk in terrain.Build() )
		{
			foreach ( var (data, material, label) in new[] { (chunk.Ground, ground, "ground"), (chunk.Cliff, cliff, "cliff") } )
			{
				if ( data.Indices.Count == 0 ) continue;

				var go = new GameObject( parent, true, $"terrain {index} {label}" );
				go.Tags.Add( "world" );
				var renderer = go.AddComponent<ModelRenderer>();
				renderer.Model = MakeModel( $"terrain_{index}_{label}", data, material, true );
				Collide( go, renderer.Model );
			}
			index++;
		}
	}

	void BuildDecals( SomaMap map, GameObject parent )
	{
		// One mesh per material and colour, instead of hundreds of tiny ones.
		var index = 0;
		foreach ( var group in map.Of( "Decal" ).Where( d => d.File != null ).GroupBy( d => (d.File, Color: d.Text( "Color" )) ) )
		{
			var data = new SomaMapMesh();
			foreach ( var decal in group ) data.AddDecal( decal );
			if ( data.Indices.Count == 0 ) continue;

			var go = new GameObject( parent, true, System.IO.Path.GetFileNameWithoutExtension( group.Key.File ) );
			var renderer = go.AddComponent<ModelRenderer>();
			renderer.Model = MakeModel( $"decal_{index++}", data, Host.Materials.GetDecal( group.Key.File ), false );
			renderer.Tint = Tint( group.Key.Color );
			renderer.RenderType = ModelRenderer.ShadowRenderType.Off;
		}
	}

	void BuildDetailMeshes( SomaMap map, GameObject parent )
	{
		foreach ( var o in map.Of( "DetailMesh" ) )
		{
			if ( StaticModel( o.File ) is not { } built ) continue;

			float[] Array( string name ) =>
				SomaMap.ParseFloats( o.Element.Elements().FirstOrDefault( e => e.Name == name )?.Value );

			var positions = Array( "DetailMeshEntityPositions" );
			var rotations = Array( "DetailMeshEntityRotations" ); // quaternions, w first

			for ( var i = 0; i < positions.Length / 3; i++ )
			{
				var go = new GameObject( parent, true, System.IO.Path.GetFileNameWithoutExtension( o.File ) );
				go.WorldPosition = V( SomaSpace.Position( new( positions[i * 3], positions[i * 3 + 1], positions[i * 3 + 2] ) ) );
				if ( rotations.Length >= i * 4 + 4 )
				{
					var q = new NQuat( rotations[i * 4 + 1], rotations[i * 4 + 2], rotations[i * 4 + 3], rotations[i * 4] );
					go.WorldRotation = R( SomaSpace.Convert( q ) );
				}
				go.AddComponent<ModelRenderer>().Model = built.Model;
			}
		}
	}

	// ------------------------------------------------------------------ entities

	void BuildEntities( SomaMap map, GameObject parent )
	{
		var props = 0;
		try { BuildEntitiesInner( map, parent, ref props ); }
		finally { if ( props > 0 ) Log.Info( $"[SOMA MAP] {props} physics props" ); }
	}

	void BuildEntitiesInner( SomaMap map, GameObject parent, ref int props )
	{
		foreach ( var o in map.Of( "Entity" ) )
		{
			if ( o.File == null ) continue;

			var go = Place( parent, o );
			var path = Host.Resolve( o.File );
			var ent = path != null ? Host.GetEntity( path ) : null;

			if ( ent != null && Model.Load( Host.ModelUrl( path ) ) is { IsError: false } model )
			{
				ModelRenderer renderer;
				if ( model.BoneCount > 0 )
				{
					var skinned = go.AddComponent<SkinnedModelRenderer>();
					skinned.UseAnimGraph = false;
					renderer = skinned;
				}
				else renderer = go.AddComponent<ModelRenderer>();

				renderer.Model = model;
				if ( o.Vars.TryGetValue( "ColorMul", out var mul ) ) renderer.Tint = Tint( mul );
				if ( o.Vars.TryGetValue( "CastShadows", out var shadows ) && shadows == "false" )
					renderer.RenderType = ModelRenderer.ShadowRenderType.Off;

				if ( ent.HasBodies && !ent.LooksLikeNpc )
				{
					var pinned = o.Vars.TryGetValue( "StaticPhysics", out var s ) && s == "true";
					if ( DynamicProps && !pinned && ent.MovingBodies == 1 && ent.JointCount == 0 && model.BoneCount == 0 )
					{
						var collider = go.AddComponent<ModelCollider>();
						collider.Model = model;
						collider.Static = false;

						var body = go.AddComponent<Rigidbody>();
						body.MassOverride = ent.Mass;
						body.LinearDamping = ent.LinearDamping;
						body.AngularDamping = ent.AngularDamping;
						body.StartAsleep = PropsStartAsleep;
						props++;
					}
					else Collide( go, model );
				}
			}
			else missing.Add( o.File );

			var effects = !o.Vars.TryGetValue( "EffectsActive", out var active ) || active != "false";
			if ( path != null && effects ) AddEntityLights( go, o, path );

			// Disabled rather than left out, so a later script port can switch it on.
			if ( !o.Bool( "Active", true ) || map.IsHiddenAtStart( o.Name ) ) go.Enabled = false;
		}
	}

	/// <summary>Lamps keep their lights in the .ent file, positioned relative to the entity.</summary>
	void AddEntityLights( GameObject go, SomaMapObject placed, string path )
	{
		if ( !entityLights.TryGetValue( path, out var lights ) )
		{
			lights = [];
			if ( ReadText( path ) is { } text )
				lights.AddRange( XEl.Parse( text ).Descendants()
					.Where( e => e.Name is "PointLight" or "SpotLight" )
					.Select( e => SomaMapObject.From( e, null ) ) );
			entityLights[path] = lights;
		}

		var rotation = SomaSpace.HplRotation( placed.Rotation );
		foreach ( var light in lights )
		{
			var position = placed.Position + NVec3.Transform( light.Position * placed.Scale, rotation );
			var turn = rotation * SomaSpace.HplRotation( light.Rotation );
			AddLight( go, light, SomaSpace.Position( position ), SomaSpace.Convert( turn ) );
		}
	}

	// ------------------------------------------------------------------ lights and atmosphere

	void BuildLights( SomaMap map, GameObject parent )
	{
		foreach ( var o in map.Objects.Where( o => o.Kind is "PointLight" or "SpotLight" ) )
			AddLight( parent, o, SomaSpace.Position( o.Position ), SomaSpace.Rotation( o.Rotation ) );

		// Box lights are HPL3's ambient fill. There's no equivalent volume, so average them into one scene ambient.
		var sum = NVec3.Zero;
		var weight = 0f;
		foreach ( var o in map.Of( "BoxLight" ) )
		{
			var color = ReadColor( o.Floats( "DiffuseColor" ), Color.Black );
			var size = o.Vec3( "Size" );
			var volume = MathF.Max( size.X * size.Y * size.Z, 0.001f );
			sum += new NVec3( color.r, color.g, color.b ) * Compress( o.Float( "Brightness", 1f ) ) * volume;
			weight += volume;
		}

		if ( weight <= 0f ) return;
		var ambient = sum / weight * AmbientBrightness;
		parent.AddComponent<AmbientLight>().Color = new Color( ambient.X, ambient.Y, ambient.Z );
	}

	static void AddLight( GameObject parent, SomaMapObject o, NVec3 position, NQuat rotation )
	{
		var color = ReadColor( o.Floats( "DiffuseColor" ), Color.White );
		var brightness = Compress( o.Float( "Brightness", 1f ) ) * LightBrightness;
		var lit = new Color( color.r * brightness, color.g * brightness, color.b * brightness );
		var radius = o.Float( "Radius", 1f ) * Inch;

		var go = new GameObject( parent, true, o.Name );
		go.WorldScale = Vector3.One;
		go.WorldPosition = V( position );
		go.WorldRotation = R( rotation );

		if ( o.Kind == "SpotLight" )
		{
			// HPL spots shine down -Z, which lands on s&box -X. s&box spots shine down +X.
			go.WorldRotation = R( rotation ) * Rotation.FromYaw( 180f );

			var spot = go.AddComponent<SpotLight>();
			spot.LightColor = lit;
			spot.Radius = radius;
			spot.ConeOuter = Math.Clamp( o.Float( "FOV", 1f ) * 90f / MathF.PI, 1f, 89f ); // full angle to half angle
			spot.ConeInner = spot.ConeOuter * 0.3f; // soft edge, HPL spots fade out
			spot.Shadows = o.Bool( "CastShadows" );
		}
		else
		{
			var point = go.AddComponent<PointLight>();
			point.LightColor = lit;
			point.Radius = radius;
			point.Shadows = o.Bool( "CastShadows" );
		}
	}

	void BuildFog( SomaMap map, GameObject world )
	{
		var fog = map.Settings?.Elements().FirstOrDefault( e => e.Name == "Fog" );
		if ( fog == null ) return;

		var o = SomaMapObject.From( fog, null );
		if ( !o.Bool( "Active" ) ) return;

		var component = Group( world, "fog" ).AddComponent<GradientFog>();
		component.Color = ReadColor( o.Floats( "Color" ), Color.Gray );
		component.StartDistance = o.Float( "FadeStart" ) * Inch;
		component.EndDistance = o.Float( "FadeEnd", 100f ) * Inch;
		component.FalloffExponent = o.Float( "FalloffExp", 1f );
		component.Height = 1_000_000f; // HPL fog is by distance only
	}

	// ------------------------------------------------------------------ sounds and spawns

	void BuildSounds( SomaMap map, GameObject parent )
	{
		foreach ( var o in map.Of( "Sound" ) )
		{
			var go = new GameObject( parent, true, o.Name );
			go.WorldPosition = V( SomaSpace.Position( o.Position ) );

			var sound = go.AddComponent<SomaMapSound>();
			sound.Event = o.Text( "SoundEntityFile" ).Replace( ".snt", "" );
			sound.Range = o.Float( "MaxDistance", 10f );
			sound.Volume = o.Float( "Volume", 1f );

			if ( !o.Bool( "Active", true ) || map.IsHiddenAtStart( o.Name ) ) go.Enabled = false;
		}
	}

	/// <summary>Soundscape boxes (background beds, gated sounds) and the ambient sounds the map script starts.</summary>
	void BuildAmbience( SomaMap map, GameObject parent )
	{
		var scapes = map.Of( "Area" ).Where( a => a.Text( "AreaType" ) == "Soundscape" ).Select( SomaSoundscape.From ).ToList();
		if ( scapes.Count > 0 )
		{
			var go = new GameObject( parent, true, "soundscapes" );
			go.AddComponent<SomaSoundscapes>().Scapes = scapes;
		}

		var ambience = map.Ambience;
		if ( ambience.Spots.Count + ambience.Roots.Count == 0 ) return;

		var positions = new Dictionary<string, Vector3>( StringComparer.OrdinalIgnoreCase );
		foreach ( var o in map.Objects )
			if ( o.Name.Length > 0 && o.Attr.ContainsKey( "WorldPos" ) )
				positions.TryAdd( o.Name, V( SomaSpace.Position( o.Position ) ) );

		var amb = new GameObject( parent, true, "ambience" );
		var component = amb.AddComponent<SomaAmbience>();
		component.Data = ambience;
		component.Positions = positions;
	}

	void BuildPlayerStarts( SomaMap map, GameObject parent )
	{
		foreach ( var o in map.Of( "Area" ).Where( a => a.Text( "AreaType" ) == "PlayerStart" ) )
		{
			var feet = o.Position - new NVec3( 0f, o.Scale.Y * 0.5f, 0f ); // WorldPos is the middle of the box

			var go = new GameObject( parent, true, o.Name );
			go.WorldPosition = V( SomaSpace.Position( feet ) );
			go.WorldRotation = R( SomaSpace.Rotation( o.Rotation ) ) * Rotation.FromYaw( 180f );
			go.AddComponent<SpawnPoint>().Priority = o.Name == "PlayerStartArea_1" ? 1 : 0;
		}
	}
}
