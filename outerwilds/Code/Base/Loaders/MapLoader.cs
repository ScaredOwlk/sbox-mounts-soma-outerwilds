using System.Numerics;

namespace Unity;

/// <summary>Part of a level that can be loaded by itself: some of its root objects, and perhaps one sector of them.</summary>
/// <param name="OwnLight">Lit by its own lamps, so it gets no sun.</param>
internal sealed record LevelPart( string[] Roots, string Sector = null, string[] Others = null, bool OwnLight = false );

internal sealed class MapLoader( SerializedFile level, string title, LevelPart part = null ) : SceneLoader<GameMount>
{
	public override string Title => title;

	readonly Dictionary<ObjectRef, MeshData> meshes = [];
	readonly Dictionary<(ObjectRef Mesh, int Surface), StaticGeometry.Part> parts = [];
	readonly Dictionary<ObjectRef, GameObject> bodies = [];
	readonly Dictionary<ObjectRef, Matrix4x4> batches = [];
	List<Model> models = [];
	/// <summary>How far a part is moved to sit at the middle of the world.</summary>
	System.Numerics.Vector3 shift;
	float top, axisTop;
	int placed, failed;
	PhysicsGroupDescription physics;

	protected override void BuildScene()
	{
		using var scan = level.Scan();
		try
		{
			var geometry = new StaticGeometry();
			(shift, top, axisTop, placed, failed) = (default, 0, 0, 0, 0);
			if ( part is null )
			{
				foreach ( var root in SceneNode.Roots( level ) )
					if ( root.IsActive ) Visit( root, null, geometry, ModelSource.LowerLods( root ) );
			}
			else VisitPart( geometry );
			foreach ( var joint in level.All( ClassId.ConfigurableJoint ) ) AddJoint( joint.Open().Reference(), JointData.Read( joint ) );

			var world = new GameObject( true, "World" );
			models = geometry.Build( world, Path );
			physics = geometry.CreatePhysics( Path );
			if ( part is not null ) Log.Info( $"[maps] {Title}: {placed} meshes, top {top:0}, {failed} objects failed" );
			if ( physics is not null )
			{
				var collider = world.AddComponent<PhysicsCollider>();
				collider.Physics = physics;
				collider.Static = true;
			}
			BuildEnvironment( new( level.All( ClassId.RenderSettings ).First() ) );
			if ( part is not null )
			{
				// The solar system's sun isn't part of any of them, and you arrive from above.
				if ( !part.OwnLight )
				{
					var sun = new GameObject( true, "Sun" ) { WorldRotation = Rotation.From( 50, 35, 0 ) };
					sun.AddComponent<DirectionalLight>().LightColor = new Color( 1, 0.93f, 0.82f );
				}
				new GameObject( true, "Spawn" ) { WorldPosition = Vector3.Up * ((axisTop > 0 ? axisTop : top) + 100) }.AddComponent<SpawnPoint>();
			}
		}
		finally
		{
			meshes.Clear();
			parts.Clear();
			bodies.Clear();
			batches.Clear();
		}
	}

	/// <summary>The bodies can be anywhere in the level's hierarchy, so every object is looked at for their names.</summary>
	void VisitPart( StaticGeometry geometry )
	{
		var roots = new List<SceneNode>();
		foreach ( var obj in level.All( ClassId.GameObject ) )
		{
			var reader = obj.Open();
			reader.SkipArray( 12 ); // components
			reader.Skip( 4 ); // layer
			if ( part.Roots.Contains( reader.String(), StringComparer.OrdinalIgnoreCase ) ) roots.Add( SceneNode.Read( obj ) );
		}
		if ( roots.Count == 0 )
		{
			Log.Warning( $"[maps] {string.Join( " and ", part.Roots )} not found" );
			return;
		}

		// A sector sits at the middle of its own map, and a whole body at the body's middle.
		static SceneNode Find( SceneNode node, string name ) => node.Name == name ? node : node.Children.Select( c => Find( c, name ) ).FirstOrDefault( n => n is not null );
		var centre = part.Sector is not null && Find( roots[0], part.Sector ) is { } sector ? sector : roots[0];
		shift = centre.World.Translation;
		foreach ( var root in roots )
		{
			// A fresh node, so that nothing below has been placed yet.
			var moved = new SceneNode( root.Object, root.Parent );
			moved.Shift( shift );
			Log.Info( $"[maps] {Title}: loading {moved}" );
			Visit( moved, null, geometry, ModelSource.LowerLods( moved ) );
		}
	}

	protected override void OnSceneUnloaded()
	{
		models = [];
		physics = null;
	}

	MeshData Mesh( ObjectRef asset )
	{
		if ( asset.IsNull ) return null;
		return meshes.TryGetValue( asset, out var mesh ) ? mesh : meshes[asset] = new( Host.Data, asset );
	}

	void Visit( SceneNode node, GameObject owner, StaticGeometry geometry, HashSet<ObjectRef> lowerLods )
	{
		try
		{
			if ( !Place( node, ref owner, geometry, lowerLods ) ) return;
		}
		catch ( Exception e )
		{
			if ( failed++ < 10 ) Log.Warning( $"[maps] {node.Name}: {e.Message}" );
		}
		VisitChildren( node, owner, geometry, lowerLods );
	}

	/// <summary>Puts one object in the map. Returns false if what hangs from it isn't wanted either.</summary>
	bool Place( SceneNode node, ref GameObject owner, StaticGeometry geometry, HashSet<ObjectRef> lowerLods )
	{
		if ( Host.IsUnwanted( node ) ) return false;

		// Nothing of the level's copy is wanted, its lights included.
		if ( Host.PlaceEntity( node ) ) return false;

		var placement = Host.ModelFor( node.Object );
		if ( placement is not null && Host.SkipPlacement( placement.Path ) ) return false;
		if ( placement is not null && ModelSource.IsSeparate( node ) && Model.Load( placement.Path ) is { IsError: false } model )
		{
			owner = PlaceModel( node, placement, model );
		}
		else if ( owner is null )
		{
			AddStatic( node, geometry, lowerLods );
		}

		foreach ( var component in node.Components )
		{
			switch ( component.Class )
			{
				case ClassId.Light: AddLight( node, LightData.Read( component ), owner, Host.LightsAreLive ); break;
				case ClassId.AudioSource: AddSound( node, AudioSourceData.Read( component ), owner ); break;
				case ClassId.ReflectionProbe: AddProbe( node, ReflectionProbeData.Read( component ) ); break;
			}
		}
		if ( Host.IsPlayerStart( node ) ) AddSpawn( node );
		return true;
	}

	void VisitChildren( SceneNode node, GameObject owner, StaticGeometry geometry, HashSet<ObjectRef> lowerLods )
	{
		foreach ( var child in node.Children )
			if ( part?.Sector is not null && part.Others.Contains( child.Name ) )
			{
				// Of the sectors, only the one asked for, switched on or not.
				if ( child.Name == part.Sector ) Visit( child, owner, geometry, lowerLods );
			}
			// The game keeps far off sectors switched off until you're near.
			else if ( child.IsActive || part is not null && child.Name.StartsWith( "Sector", StringComparison.OrdinalIgnoreCase ) )
				Visit( child, owner, geometry, lowerLods );
	}

	void AddStatic( SceneNode node, StaticGeometry geometry, HashSet<ObjectRef> lowerLods )
	{
		foreach ( var part in ModelSource.PartsOf( Host, node ) )
		{
			var renderer = part.Renderer;
			if ( lowerLods.Contains( renderer.Self ) ) continue;
			var matrix = node.World;
			if ( renderer.IsBatched && !batches.TryGetValue( renderer.BatchRoot, out matrix ) )
				{
				matrix = renderer.BatchRoot.IsNull ? Matrix4x4.Identity : SceneNode.Read( renderer.BatchRoot.Open().Reference() ).World;
				matrix.Translation -= shift;
				batches[renderer.BatchRoot] = matrix;
			}
			var mesh = Mesh( part.Mesh );
			int available = renderer.IsBatched ? renderer.SubMeshCount : mesh.SubMeshes.Length;
			for ( int i = 0; i < Math.Min( renderer.Materials.Length, available ); i++ )
				AddPart( geometry, part.Mesh, mesh, renderer.FirstSubMesh + i, matrix, Host.LoadMaterial( renderer.Materials[i] ), renderer.CastsShadows );
		}

		if ( Host.IsPassable( node ) ) return;
		foreach ( var component in node.Components )
			if ( ColliderData.Is( component.Class ) && new ColliderData( component ) is { IsSolid: true } shape )
				{
				// Terrain's collision meshes are streamed as well.
				var solid = shape.Mesh.IsNull && shape.Type == ClassId.MeshCollider ? Host.StreamedMesh( node ) : shape.Mesh;
				Geometry.AddShape( geometry.Body( Host.SurfaceName( shape.Surface ) ), Mesh( solid ), shape, node.World, false );
			}
	}

	void AddPart( StaticGeometry geometry, ObjectRef asset, MeshData mesh, int surface, Matrix4x4 matrix, Material material, bool shadows )
	{
		if ( surface >= mesh.SubMeshes.Length ) return;
		StaticGeometry.Part Convert( Matrix4x4 place )
		{
			var vertices = Geometry.Vertices( mesh, mesh.SubMeshes[surface], place );
			return new( vertices, Geometry.Indices( mesh, mesh.SubMeshes[surface], place ), BBox.FromPoints( vertices.Select( v => v.Position ) ) );
		}

		// Objects that are sheared by their parents can't be placed with a scale, so they get their own vertices.
		bool decomposed = matrix.TryDecompose( out var transform );
		Track( decomposed ? Convert( Matrix4x4.Identity ).Bounds.Transform( transform ) : Convert( matrix ).Bounds );
		if ( !decomposed )
		{
			geometry.Add( Convert( matrix ), Transform.Zero, material, shadows );
			return;
		}
		if ( !parts.TryGetValue( (asset, surface), out var part ) ) parts[(asset, surface)] = part = Convert( Matrix4x4.Identity );
		geometry.Add( part, transform, material, shadows );
	}

	/// <summary>Where the top of a part is, for arriving above it.</summary>
	void Track( BBox box )
	{
		placed++;
		top = Math.Max( top, box.Maxs.z );
		if ( box.Mins.x <= 0 && box.Maxs.x >= 0 && box.Mins.y <= 0 && box.Maxs.y >= 0 ) axisTop = Math.Max( axisTop, box.Maxs.z );
	}

	GameObject PlaceModel( SceneNode node, ModelLoader placement, Model model )
	{
		node.World.TryDecompose( out var transform );
		transform.Scale /= placement.Scale;
		var go = new GameObject( false, node.Name ) { WorldTransform = transform };
		if ( model.BoneCount > 0 )
		{
			var renderer = go.AddComponent<SkinnedModelRenderer>();
			renderer.Model = model;
			renderer.UseAnimGraph = false;
			if ( model.AnimationCount > 0 )
			{
				renderer.Sequence.Name = model.GetAnimationName( 0 );
				renderer.Sequence.Looping = true;
			}
		}
		else
		{
			// Only props can break.
			if ( model.Data.Health > 0 ) go.AddComponent<Prop>().Model = model;
			else
			{
				go.AddComponent<ModelRenderer>().Model = model;
				go.AddComponent<ModelCollider>().Model = model;
				go.AddComponent<Rigidbody>();
			}
			bodies[node.Object] = go;
		}
		go.Enabled = true;
		return go;
	}

	void AddJoint( ObjectRef obj, JointData data )
	{
		if ( !bodies.TryGetValue( obj, out var body ) ) return;
		var node = SceneNode.Read( obj );
		var other = data.Body.IsNull ? null : bodies.GetValueOrDefault( data.Body.Open().Reference() );
		var axis = Geometry.Direction( node.World, Space.Direction( data.Axis ) );
		GameObject End( GameObject parent )
		{
			var end = Place( node, parent, "Joint", data.Anchor );
			// Ball joints twist around their Z axis.
			end.WorldRotation = Rotation.FromToRotation( Vector3.Up, axis );
			return end;
		}

		var go = End( body );
		Joint joint;
		if ( data is { Twist: { x: 0, y: 0 }, Swing: 0 } )
			joint = go.AddComponent<FixedJoint>();
		else
		{
			var ball = go.AddComponent<BallJoint>();
			ball.TwistLimitEnabled = data.Twist is not null;
			// Turning is the other way around with Unity's left-handed axes.
			if ( data.Twist is { } twist ) ball.TwistLimit = new( -twist.y, -twist.x );
			ball.SwingLimitEnabled = data.Swing is not null;
			ball.SwingLimit = new( 0, data.Swing ?? 0 );
			joint = ball;
		}
		if ( other is not null ) joint.Body = End( other );
	}

	static GameObject Place( SceneNode node, GameObject parent, string name, Vector3 offset = default )
	{
		node.World.TryDecompose( out var transform );
		return new( true, name )
		{
			Parent = parent,
			WorldTransform = new( node.World.Transform( Space.Position( offset ) ), transform.Rotation )
		};
	}

	/// <summary>Makes lights as strong as Unity's, which have their intensity at a distance of one meter.</summary>
	const float Attenuation = 10000 / (Space.Scale * Space.Scale);

	static void AddLight( SceneNode node, LightData data, GameObject owner, bool withBaked )
	{
		// Baked lights are only in lightmaps, so they do nothing by themselves.
		// There are no lightmaps here, so a map that has nothing else to see by uses them as lamps.
		if ( !data.IsEnabled || data.IsBaked && !withBaked ) return;
		var go = Place( node, owner, node.Name );
		var color = data.Color.ToLinear();
		var linear = new Color( color.x, color.y, color.z ) * data.Intensity;
		Light light;
		switch ( data.Type )
		{
			case LightData.Directional:
				light = go.AddComponent<DirectionalLight>();
				break;
			case LightData.Spot:
				var spot = go.AddComponent<SpotLight>();
				spot.Radius = data.Range * Space.Scale;
				spot.Attenuation = Attenuation;
				spot.ConeOuter = data.SpotAngle / 2;
				spot.ConeInner = data.InnerSpotAngle / 2;
				light = spot;
				break;
			default:
				var point = go.AddComponent<PointLight>();
				point.Radius = data.Range * Space.Scale;
				point.Attenuation = Attenuation;
				light = point;
				break;
		}
		light.LightColor = linear;
		light.Shadows = data.HasShadows;
	}

	void AddSound( SceneNode node, AudioSourceData data, GameObject owner )
	{
		if ( !data.IsEnabled || !data.PlayOnAwake || !data.Loop || data.Mute || data.Volume <= 0 ) return;
		if ( Host.PathOf( data.Clip ) is not { } path || SoundFile.Load( path ) is not { } file ) return;

		var sound = Place( node, owner, node.Name ).AddComponent<SoundPointComponent>();
		sound.SoundEvent = new()
		{
			Sounds = [file],
			Volume = data.Volume,
			Pitch = data.Pitch,
			Distance = data.MaxDistance * Space.Scale,
			EmbeddedResource = new() { ResourceCompiler = "embed" }
		};
		sound.Repeat = true;
		sound.MinRepeatTime = sound.MaxRepeatTime = 0;
	}

	void AddProbe( SceneNode node, ReflectionProbeData data )
	{
		if ( !data.IsEnabled || Host.LoadTexture( data.Texture ) is not { } texture ) return;
		// Probes face along the world's axes whichever way their object does. In Unity those are mirrored, hence the negative scale.
		var go = new GameObject( true, node.Name )
		{
			WorldTransform = new( node.World.Transform( Vector3.Zero ), Rotation.LookAt( Vector3.Left, Vector3.Backward ), -1 )
		};
		var probe = go.AddComponent<EnvmapProbe>( false );
		probe.Mode = EnvmapProbe.EnvmapProbeMode.CustomTexture;
		probe.Texture = texture;
		probe.TintColor = Color.White * data.Intensity;
		probe.Projection = data.HasParallax ? SceneCubemap.ProjectionMode.Box : SceneCubemap.ProjectionMode.Sphere;
		probe.Bounds = BBox.FromPositionAndSize( data.Center * Space.Scale, data.Size * Space.Scale );
		probe.Feathering = Math.Max( data.BlendDistance * Space.Scale, 1 );
		probe.Priority = data.Importance;
		probe.Enabled = true;
	}

	static void AddSpawn( SceneNode node )
	{
		var go = Place( node, null, "Spawn" );
		go.WorldRotation = Rotation.FromYaw( go.WorldRotation.Yaw() );
		go.AddComponent<SpawnPoint>();
	}

	void BuildEnvironment( RenderSettingsData settings )
	{
		var sky = new GameObject( true, "Sky" );
		if ( Host.LoadMaterial( settings.Skybox ) is { } material )
		{
			var box = sky.AddComponent<SkyBox2D>();
			box.SkyMaterial = material;
			box.SkyIndirectLighting = false;
		}

		Host.ConfigureSky( sky, settings );
		sky.AddComponent<AmbientLight>().Color = new( settings.Ambient.x, settings.Ambient.y, settings.Ambient.z );

		if ( !settings.HasFog || !settings.IsLinearFog ) return;
		// This fog fades out below its object's height, so it's placed above everything.
		var go = new GameObject( true, "Fog" ) { WorldPosition = Vector3.Up * 1000000 };
#pragma warning disable CS0618 // The fog that replaces it can't end at a distance.
		var fog = go.AddComponent<GradientFog>();
#pragma warning restore CS0618
		fog.Height = 1000000;
		fog.Color = settings.FogColor.ToLinear();
		fog.StartDistance = settings.FogStart * Space.Scale;
		fog.EndDistance = settings.FogEnd * Space.Scale;
	}
}
