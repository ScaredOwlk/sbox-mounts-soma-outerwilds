using System.Numerics;

namespace Unity.OuterWilds;

/// <summary>What the ship is made of, read from the level it sits in.</summary>
internal static class ShipData
{
	public const string Name = "Ship_Body";
	const float Meter = Space.Scale;

	public readonly record struct Lamp( string Name, Transform Place, LightData Light );
	/// <summary>A thruster's flame, the way it pushes the ship, and how long its mesh is.</summary>
	public readonly record struct Flame( Transform Place, string Model, Vector3 Push, float Length, string Material );
	public static readonly List<Flame> Flames = [];

	public static string Body, Hatch;
	public static readonly List<Lamp> Lamps = [];
	/// <summary>Where the pivot is, how the hatch is turned when shut, and which way it swings to open.</summary>
	public static Transform HatchShut;
	public static float HatchSwing = 180;
	/// <summary>The middle of the closed hatch and its size.</summary>
	public static Vector3 HatchCentre, HatchSize, Seat;
	public static BBox Bounds;
	public static readonly Dictionary<string, string> Sounds = [];
	public static readonly Dictionary<ObjectRef, string> Materials = [];

	/// <summary>Words that the clip for each cue has in its name, best first.</summary>
	static readonly (string Cue, string[][] Words)[] cues =
	[
		("buckle", [["cockpit", "buckleup"], ["buckle"]]), ("unbuckle", [["unbuckle"]]),
		("lightson", [["headlightson"], ["headlight", "on"]]), ("lightsoff", [["headlightsoff"], ["headlight", "off"]]),
		("ignition", [["thrustignition"], ["ship", "ignition"]]),
		("thrust", [["ship", "thrust", "translat"], ["ship", "thrust", "lp"], ["ship", "thrust"]]),
		("ambient", [["cabinambience"], ["cabin", "ambien"], ["ship", "ambien"]]),
		("alarm", [["masteralarm"], ["ship", "alarm"]]),
		("hatchopen", [["hatchopen"], ["hatch", "open"]]), ("hatchclose", [["hatchclose"], ["hatch", "close"]]),
		("impactlight", [["shipimpact", "nodamage"], ["ship", "impact"]]),
		("impactdamage", [["shipimpact", "lightdamage"], ["ship", "impact", "damage"], ["ship", "impact"]]),
		("impactheavy", [["shipimpact", "heavydamage"], ["ship", "impact", "heavy"], ["ship", "impact"]])
	];

	public static void Clear()
	{
		(Body, Hatch) = (null, null);
		Lamps.Clear();
		Flames.Clear();
		Sounds.Clear();
	}

	public static void FindSounds( GameMount mount )
	{
		var all = mount.SoundPaths.Select( p => (Path: p, Name: new string( System.IO.Path.GetFileNameWithoutExtension( p ).Where( char.IsLetterOrDigit ).Select( char.ToLowerInvariant ).ToArray() )) )
			.OrderBy( s => s.Name ).ToList();
		foreach ( var (cue, sets) in cues )
		{
			var path = sets.Select( words => all.FirstOrDefault( s => words.All( s.Name.Contains ) && (cue == "unbuckle" || !s.Name.Contains( "unbuckle" )) ).Path ).FirstOrDefault( p => p is not null );
			if ( path is not null ) Sounds[cue] = path;
			Log.Info( $"[ship] sound {cue}: {(path is null ? "none found" : System.IO.Path.GetFileNameWithoutExtension( path ))}" );
		}
	}

	static bool Under( SceneNode node, params string[] words )
	{
		for ( ; node?.Parent is not null; node = node.Parent )
			if ( words.Any( w => node.Name.Contains( w, StringComparison.OrdinalIgnoreCase ) ) ) return true;
		return false;
	}

	/// <summary>Every object under one that is switched on.</summary>
	public static IEnumerable<SceneNode> All( SceneNode node )
	{
		yield return node;
		foreach ( var child in node.Children )
			if ( child.IsActive || child.Name.Contains( "Light", StringComparison.Ordinal ) )
				foreach ( var below in All( child ) ) yield return below;
	}

	public static bool Drawn( SceneNode node ) => !Under( node, "ShockLayer", "Shadowcaster", "DamageEffect", "DamageDecal", "DamageIndicator", "_Damaged",
		"Stencil", "ThrusterWash", "Effects_", "Explosion", "Proxy", "PlaneOffset", "BeamVolume", "Collision", "Colliders", "Volumes", "ShipDetector", "TractorBeam",
		"Canvas", "Minimap", "Marker", "LockOn", "Vignette", "Splash", "SpawnRoot", "ShipThrustIndicator" );

	/// <summary>Screen effects and map icons are far bigger or further out than any part of the ship.</summary>
	public static bool Fits( BBox box ) => Math.Max( box.Size.x, Math.Max( box.Size.y, box.Size.z ) ) < 16 * Meter && box.Center.Length < 10 * Meter;

	public static bool Solid( SceneNode node ) => !Under( node, "ExteriorOnly", "Hatch_Collision", "Volumes", "Trigger", "Effects_", "Repair", "ShipDetector" );

	static Vector3 Middle( SceneNode node, Matrix4x4 place, MeshData mesh, out Vector3 size )
	{
		var box = BBox.FromPoints( mesh.Positions.Select( p => place.Transform( Space.Position( p ) ) ) );
		size = box.Size;
		return box.Center;
	}

	static IEnumerable<SceneNode> Everything( SceneNode node ) => node.Children.SelectMany( Everything ).Prepend( node );

	/// <summary>
	/// Each flame hangs under an object named for the way it pushes. The game keeps them at no size until they fire, so
	/// their place is read without the scale.
	/// </summary>
	static void FindFlames( GameMount mount, MountContext context, SceneNode root, Matrix4x4 scale )
	{
		(string Word, Vector3 Push)[] ways = [("Forward", Vector3.Forward), ("Backward", Vector3.Backward), ("Up", Vector3.Up), ("Down", Vector3.Down), ("Left", Vector3.Left), ("Right", Vector3.Right)];
		foreach ( var node in Everything( root ) )
		{
			if ( !node.Name.Contains( "ThrusterFlame", StringComparison.OrdinalIgnoreCase ) || node.Parent is not { } thruster ) continue;
			var way = ways.FirstOrDefault( w => thruster.Name.StartsWith( w.Word, StringComparison.OrdinalIgnoreCase ) );
			var part = EntityPartLoader.Renderers( node ).FirstOrDefault();
			if ( way.Word is null || part is null || part.Materials.Length == 0 ) continue;

			var reader = node.Component( ClassId.Transform ).Open();
			reader.Skip( 12 ); // owner
			var rotation = Space.Rotate( reader.Quaternion() );
			var position = Space.Position( reader.Vector3() );
			(thruster.RelativeTo( root ) * scale).TryDecompose( out var parent );
			var place = new Transform( parent.Position, parent.Rotation ).ToWorld( new Transform( position, rotation ) );

			var filter = node.Component( ClassId.MeshFilter );
			if ( filter.IsNull ) continue;
			var mesh = filter.Open();
			mesh.Reference();
			var asset = mesh.Reference();
			if ( asset.IsNull ) continue;
			var box = BBox.FromPoints( new MeshData( mount.Data, asset ).Positions.Select( p => Space.Position( p ) ) );

			var model = new EntityPartLoader( node.Object );
			context.Add( ResourceType.Model, $"entities/ship/flame_{Flames.Count}.vmdl", model );
			var glow = new FlameMaterialLoader( part.Materials[0] );
			context.Add( ResourceType.Material, $"entities/ship/flame_{Flames.Count}.vmat", glow );
			Flames.Add( new( place, model.Path, way.Push, Math.Max( box.Size.x, Math.Max( box.Size.y, box.Size.z ) ), glow.Path ) );
		}
		Log.Info( $"[ship] {Flames.Count} thruster flames" );
	}

	public static void Register( GameMount mount, MountContext context, ObjectRef obj )
	{
		var root = SceneNode.Read( obj );
		var nodes = All( root ).ToList();
		var size = ModelSource.ScaleOf( root );
		var scale = Matrix4x4.CreateScale( size.x, size.y, size.z );
		Transform Place( SceneNode node )
		{
			(node.RelativeTo( root ) * scale).TryDecompose( out var t );
			return new( t.Position, t.Rotation );
		}

		FindFlames( mount, context, root, scale );

		foreach ( var node in nodes )
		{
			if ( node.Component( ClassId.Light ) is not { IsNull: false } component || Under( node, "Damage", "Indicator", "Alarm", "TractorBeam", "Effects_" ) ) continue;
			var light = LightData.Read( component );
			bool headlight = node.Name is "SpotLight_HEA_Headlights" or "SpotLight_HEA_Landinglight";
			if ( headlight || light.IsEnabled && node.IsActive && light.Intensity > 0 ) Lamps.Add( new( node.Name, Place( node ), light ) );
		}

		Seat = nodes.FirstOrDefault( n => n.Name == "CockpitAttachPoint" ) is { } seat ? Place( seat ).Position : Vector3.Up * Meter;

		// The ship's materials are made again, for its glass and its whole-ship occlusion.
		var materials = new Dictionary<ObjectRef, ResourceLoader<GameMount>>();
		foreach ( var node in Everything( root ) )
			foreach ( var renderer in EntityPartLoader.Renderers( node ) )
				foreach ( var material in renderer.Materials )
					if ( !material.IsNull && !materials.ContainsKey( material ) )
					{
						var made = new ShipMaterialLoader( material );
						context.Add( ResourceType.Material, $"entities/ship/material_{materials.Count}.vmat", made );
						materials[material] = made;
					}
		Materials.Clear();
		foreach ( var (material, made) in materials ) Materials[material] = made.Path;

		var body = new ShipModelLoader( obj, false );
		context.Add( ResourceType.Model, "entities/ship/body.vmdl", body );
		Body = body.Path;

		var pivot = nodes.FirstOrDefault( n => n.Name == "HatchPivot" );
		var shut = nodes.FirstOrDefault( n => n.Name == "Hatch_Collision_Closed" );
		if ( pivot is not null )
		{
			var loader = new ShipModelLoader( pivot.Object, true );
			context.Add( ResourceType.Model, "entities/ship/hatch.vmdl", loader );
			Hatch = loader.Path;
			HatchShut = Place( pivot );
			HatchSwing = 180;
			HatchCentre = HatchShut.Position;
			HatchSize = new( 2 * Meter, 2 * Meter, Meter / 4 );
		}

		var meshPart = shut?.Component( ClassId.MeshCollider ) is { IsNull: false } collider && new ColliderData( collider ) is { Mesh.IsNull: false } shape
			? new MeshData( mount.Data, shape.Mesh ) : null;
		if ( pivot is not null && meshPart is not null )
		{
			HatchCentre = Middle( shut, shut.RelativeTo( root ) * scale, meshPart, out HatchSize );
			// The hatch's own mesh says whether the level has it open or shut: the pivot turns half way round between them.
			var leaf = All( pivot ).SelectMany( n => ModelSource.PartsOf( mount, n ).Select( p => (Node: n, p.Mesh) ) ).FirstOrDefault();
			if ( leaf.Node is not null )
			{
				var local = Middle( leaf.Node, leaf.Node.RelativeTo( pivot ) * scale, new MeshData( mount.Data, leaf.Mesh ), out _ );
				var turned = Rotation.FromAxis( Vector3.Left, 180 );
				if ( (HatchShut.PointToWorld( turned * local ) - HatchCentre).Length < (HatchShut.PointToWorld( local ) - HatchCentre).Length )
					HatchShut = new( HatchShut.Position, HatchShut.Rotation * turned );
				// Down and out, not up through the floor.
				var half = HatchShut.Rotation * Rotation.FromAxis( Vector3.Left, 90 );
				HatchSwing = (HatchShut.Position + half * local).z < HatchCentre.z ? 180 : -180;
			}
		}

		var prefab = new ShipPrefab();
		prefab.Tags.Add( "item" );
		context.Add( ResourceType.PrefabFile, "entities/items/ship", prefab );
		Log.Info( $"[ship] read {nodes.Count} objects, {Lamps.Count} lights, hatch {(Hatch is null ? "missing" : "found")}" );
	}
}

/// <summary>Everything that stays put on the ship as one model with its collision, or the hatch in the space of its pivot.</summary>
internal sealed class ShipModelLoader( ObjectRef obj, bool hatch ) : ResourceLoader<GameMount>
{
	protected override object Load()
	{
		var root = SceneNode.Read( obj );
		var size = ModelSource.ScaleOf( root );
		var scale = Matrix4x4.CreateScale( size.x, size.y, size.z );
		var meshes = new Dictionary<ObjectRef, MeshData>();
		MeshData Read( ObjectRef asset ) => meshes.TryGetValue( asset, out var mesh ) ? mesh : meshes[asset] = new( Host.Data, asset );

		var surfaces = new Dictionary<ObjectRef, (List<BakedVertex> Vertices, List<int> Indices)>();
		var builder = Model.Builder.WithName( Path );
		var body = hatch ? null : builder.AddBody( 3000, Surface.FindByName( "metal" ) );
		var nodes = hatch ? ShipData.All( root ) : ShipData.All( root ).Where( n => !IsHatch( n ) );
		foreach ( var node in nodes )
		{
			var matrix = node.RelativeTo( root ) * scale;
			if ( hatch || ShipData.Drawn( node ) )
			{
				foreach ( var renderer in EntityPartLoader.Renderers( node ) )
				{
					var source = renderer.SkinnedMesh;
					if ( renderer.Self.Class == ClassId.MeshRenderer && node.Component( ClassId.MeshFilter ) is { IsNull: false } filter )
					{
						var reader = filter.Open();
						reader.Reference();
						source = reader.Reference();
					}
					if ( source.IsNull || source.Class != ClassId.Mesh || renderer.IsBatched ) continue;
					var data = Read( source );
					for ( int i = 0; i < Math.Min( renderer.Materials.Length, data.SubMeshes.Length ); i++ )
					{
						var part = data.SubMeshes[i];
						var placed = Geometry.Vertices( data, part, matrix );
						if ( placed.Length == 0 || !ShipData.Fits( BBox.FromPoints( placed.Select( v => v.Position ) ) ) )
						{
							if ( placed.Length > 0 ) Log.Info( $"[ship] left out {node.Name}" );
							continue;
						}
						if ( !surfaces.TryGetValue( renderer.Materials[i], out var surface ) ) surfaces[renderer.Materials[i]] = surface = ([], []);
						int first = surface.Vertices.Count;
						for ( int v = 0; v < placed.Length; v++ )
							surface.Vertices.Add( new()
							{
								Position = placed[v].Position,
								Normal = placed[v].Normal,
								Tangent = placed[v].Tangent,
								TexCoord = placed[v].TexCoord,
								Color = placed[v].Color,
								TexCoord2 = data.TexCoords2 is { } second ? second[part.FirstVertex + v] : placed[v].TexCoord
							} );
						surface.Indices.AddRange( Geometry.Indices( data, part, matrix ).Select( n => n + first ) );
					}
				}
			}

			if ( body is null || !ShipData.Solid( node ) ) continue;
			foreach ( var component in node.Components )
				if ( ColliderData.Is( component.Class ) && new ColliderData( component ) is { IsSolid: true } shape )
					Geometry.AddShape( body, shape.Mesh.IsNull ? null : Read( shape.Mesh ), shape, matrix, true );
		}

		foreach ( var (material, (vertices, indices)) in surfaces )
		{
			if ( indices.Count == 0 ) continue;
			var look = ShipData.Materials.TryGetValue( material, out var made ) ? Material.Load( made ) : Host.LoadMaterial( material );
			var mesh = new Mesh( look ) { Bounds = BBox.FromPoints( vertices.Select( v => v.Position ) ) };
			mesh.CreateVertexBuffer( vertices.Count, vertices );
			mesh.CreateIndexBuffer( indices.Count, indices );
			builder.AddMesh( mesh );
		}
		return builder.Create();

		static bool IsHatch( SceneNode node )
		{
			for ( ; node is not null; node = node.Parent )
				if ( node.Name == "HatchPivot" ) return true;
			return false;
		}
	}
}

/// <summary>A material of the ship's, with clear glass and its occlusion read from the second texture coordinates.</summary>
internal sealed class ShipMaterialLoader( ObjectRef asset ) : ResourceLoader<GameMount>
{
	protected override object Load()
	{
		var data = new MaterialData( asset.Open(), asset.File.Fields );
		var material = StandardMaterial.Create( Host, Path, data );
		var name = $"{asset.Name} {Host.ShaderName( data.Shader )}";
		if ( name.Contains( "glass", StringComparison.OrdinalIgnoreCase ) || name.Contains( "window", StringComparison.OrdinalIgnoreCase ) )
		{
			material.SetFeature( "F_TRANSLUCENT", 1 );
			material.SetFeature( "F_ALPHA_TEST", 0 );
			material.SetFeature( "F_RENDER_BACKFACES", 1 );
			var color = data.Color( "_Color", Color.White );
			material.Set( "g_vColorTint", color.WithAlpha( Math.Min( color.a, 0.18f ) ).ToLinear() );
		}

		var baked = data.Textures.Values.Select( t => t.Texture )
			.FirstOrDefault( t => !t.IsNull && Host.TextureName( t ) is var n && n.StartsWith( "Ship", StringComparison.OrdinalIgnoreCase ) && n.EndsWith( "_AO", StringComparison.OrdinalIgnoreCase ) );
		if ( !baked.IsNull && MapPacking.Channel( Host, baked, 1 ) is { } occlusion )
		{
			material.SetFeature( "F_SECONDARY_UV", 1 );
			material.Set( "g_bUseSecondaryUvForAmbientOcclusion", 1 );
			material.Set( "g_tAmbientOcclusion", occlusion );
		}
		return material;
	}
}

/// <summary>A thruster flame: see-through and lit from itself.</summary>
internal sealed class FlameMaterialLoader( ObjectRef asset ) : ResourceLoader<GameMount>
{
	protected override object Load()
	{
		var material = StandardMaterial.Create( Host, Path, new( asset.Open(), asset.File.Fields ) );
		material.SetFeature( "F_TRANSLUCENT", 1 );
		material.SetFeature( "F_ALPHA_TEST", 0 );
		material.SetFeature( "F_RENDER_BACKFACES", 1 );
		material.SetFeature( "F_SELF_ILLUM", 1 );
		material.Set( "g_vColorTint", new Vector4( 1, 0.55f, 0.2f, 0.55f ) );
		material.Set( "g_tSelfIllumMask", Texture.White );
		material.Set( "g_vSelfIllumTint", new Vector4( 1, 0.5f, 0.15f, 1 ) );
		material.Set( "g_flSelfIllumScale", 4 );
		return material;
	}
}

/// <summary>
/// The ship. Use the seat to fly it, walk under it to be drawn up through the hatch, and use the hatch from inside to get out.
/// Hard knocks damage it, and holding use on a damaged ship repairs it.
/// </summary>
[Title( "Ship" )]
public sealed class Ship : Component, Component.IDamageable, Component.IPressable, Component.ICollisionListener, ICameraModifier
{
	const float Meter = Space.Scale;
	const float Thrust = 26 * Meter, LiftThrust = 36 * Meter, TurnSpeed = 1.6f, IgnitionTime = 1;
	/// <summary>The speeds of a knock that start to damage the hull and that wreck a side outright. The game's are far higher.</summary>
	const float HurtSpeed = 8, WreckSpeed = 50;
	const float HullRepairTime = 5, ComponentRepairTime = 3;

	public enum Part { LeftThruster = 1, RightThruster = 2, Headlights = 4, FuelTank = 8, Electrical = 16 }
	static readonly string[] sides = ["front", "back", "left", "right", "top", "bottom"];

	[Sync( SyncFlags.FromHost )] public GameObject Pilot { get; set; }
	[Sync( SyncFlags.FromHost )] public bool HatchOpen { get; set; }
	[Sync( SyncFlags.FromHost )] public bool LightsOn { get; set; }
	[Sync( SyncFlags.FromHost )] public int Broken { get; set; }
	[Sync( SyncFlags.FromHost )] public int Breached { get; set; }
	[Sync( SyncFlags.FromHost )] public float Fuel { get; set; } = 1;
	/// <summary>Which way the thrusters are pushing, in the ship's space.</summary>
	[Sync( SyncFlags.FromHost )] public Vector3 Pushing { get; set; }

	// Host only.
	readonly float[] integrity = [1, 1, 1, 1, 1, 1];
	readonly Dictionary<Part, float> repair = [];
	Vector3 move, turn;
	bool brake, needsIgnition, igniting;
	TimeSince sinceIgnition, sinceImpact = 10, sinceSteer;
	Vector3 lastPosition, speedBefore;

	// Everywhere.
	GameObject body, hatch, hatchBlock, beam;
	readonly List<(ShipData.Lamp Lamp, Light Light)> lamps = [];
	readonly List<(ShipData.Flame Flame, GameObject Object)> flames = [];
	readonly List<float> burn = [];
	PointLight warning;
	// The beam's pull on whoever is at this machine.
	PlayerController lifted;
	Vector3 liftedFrom;
	TimeSince liftedFor;
	bool liftMotion, liftColliders;
	float swing;
	bool wasOpen, wasOn;
	SoundHandle ambient, thruster, alarm;
	TimeSince flicker = 10;

	// Only for whoever is at this machine.
	PlayerController seated;
	bool hadInput, hadLook, hadMotion, hadColliders, dropped;
	TimeSince sinceSeated, sinceAsked;
	Angles look, freeLook;

	int ICameraModifier.CameraOrder => 310;

	Vector3 SeatPoint => WorldTransform.PointToWorld( ShipData.Seat );
	Vector3 HatchPoint => WorldTransform.PointToWorld( ShipData.HatchCentre );

	bool Has( Part part ) => (Broken & (int)part) != 0;
	bool Damaged => Broken != 0 || Breached != 0;

	bool Build()
	{
		if ( body.IsValid() ) return true;
		if ( ShipData.Body is null || Model.Load( ShipData.Body ) is not { IsError: false } model ) return false;

		GameObject Child( GameObject parent, string name )
		{
			var go = new GameObject( parent, true, name );
			go.Flags |= GameObjectFlags.NotSaved | GameObjectFlags.NotNetworked;
			return go;
		}

		ShipData.Bounds = model.Bounds;
		body = Child( GameObject, "Body" );
		body.AddComponent<ModelRenderer>().Model = model;

		if ( ShipData.Hatch is not null && Model.Load( ShipData.Hatch ) is { IsError: false } leaf )
		{
			hatch = Child( GameObject, "Hatch" );
			hatch.LocalTransform = ShipData.HatchShut;
			hatch.AddComponent<ModelRenderer>().Model = leaf;
			hatchBlock = Child( GameObject, "Hatch block" );
			hatchBlock.LocalPosition = ShipData.HatchCentre;
			hatchBlock.AddComponent<BoxCollider>().Scale = ShipData.HatchSize;
		}

		beam = Child( GameObject, "Tractor beam" );
		beam.LocalPosition = ShipData.HatchCentre + Vector3.Down * 1.5f * Meter;
		var glow = beam.AddComponent<PointLight>();
		glow.LightColor = new Color( 0.3f, 0.7f, 0.5f ) * 2;
		glow.Radius = 5 * Meter;
		glow.Attenuation = 10000 / (Meter * Meter);
		beam.Enabled = false;

		flames.Clear();
		burn.Clear();
		foreach ( var flame in ShipData.Flames )
		{
			if ( Model.Load( flame.Model ) is not { IsError: false } shape ) continue;
			var go = Child( GameObject, "Flame" );
			go.LocalPosition = flame.Place.Position;
			go.LocalRotation = flame.Place.Rotation;
			var renderer = go.AddComponent<ModelRenderer>();
			renderer.Model = shape;
			renderer.MaterialOverride = Material.Load( flame.Material );
			renderer.RenderType = ModelRenderer.ShadowRenderType.Off;
			var fire = go.AddComponent<PointLight>();
			fire.LightColor = new Color( 1, 0.45f, 0.15f ) * 2;
			fire.Radius = 4 * Meter;
			fire.Attenuation = 10000 / (Meter * Meter);
			fire.Shadows = false;
			go.Enabled = false;
			flames.Add( (flame, go) );
			burn.Add( 0 );
		}

		var warn = Child( GameObject, "Warning light" );
		warn.LocalPosition = ShipData.Seat + Vector3.Up * 1.2f * Meter;
		warning = warn.AddComponent<PointLight>();
		warning.LightColor = new Color( 1, 0.05f, 0.02f ) * 3;
		warning.Radius = 7 * Meter;
		warning.Attenuation = 10000 / (Meter * Meter);
		warning.Shadows = false;
		warning.Enabled = false;

		lamps.Clear();
		foreach ( var lamp in ShipData.Lamps )
		{
			var go = Child( GameObject, lamp.Name );
			go.LocalTransform = lamp.Place;
			Light light;
			if ( lamp.Light.Type == LightData.Spot )
			{
				var spot = go.AddComponent<SpotLight>();
				spot.Radius = lamp.Light.Range * Meter;
				spot.Attenuation = 10000 / (Meter * Meter);
				spot.ConeOuter = lamp.Light.SpotAngle / 2;
				spot.ConeInner = lamp.Light.InnerSpotAngle / 2;
				light = spot;
			}
			else
			{
				var point = go.AddComponent<PointLight>();
				point.Radius = lamp.Light.Range * Meter;
				point.Attenuation = 10000 / (Meter * Meter);
				light = point;
			}
			var linear = lamp.Light.Color.ToLinear();
			light.LightColor = new Color( linear.x, linear.y, linear.z ) * lamp.Light.Intensity;
			light.Shadows = false;
			lamps.Add( (lamp, light) );
		}
		return true;
	}

	SoundHandle Play( string cue, float volume = 1 )
	{
		if ( !ShipData.Sounds.TryGetValue( cue, out var path ) || SoundFile.Load( path ) is not { } file ) return null;
		var sound = Sound.PlayFile( file, volume );
		if ( !sound.IsValid() ) return null;
		sound.Parent = GameObject;
		sound.FollowParent = true;
		sound.Position = SeatPoint;
		sound.Distance = 80 * Meter;
		sound.Falloff = new Curve( new( 0, 1 ), new( 0.15f, 0.9f ), new( 0.4f, 0.55f ), new( 0.7f, 0.25f ), new( 1, 0 ) );
		return sound;
	}

	void Loop( ref SoundHandle handle, string cue, bool wanted, float volume = 1 )
	{
		if ( !wanted )
		{
			handle?.Stop( 0.5f );
			handle = null;
		}
		else if ( !handle.IsValid() || handle.IsStopped ) handle = Play( cue, volume );
	}

	protected override void OnUpdate()
	{
		if ( !Build() ) return;

		if ( HatchOpen != wasOpen ) Play( HatchOpen ? "hatchopen" : "hatchclose" );
		if ( LightsOn != wasOn ) Play( LightsOn ? "lightson" : "lightsoff" );
		(wasOpen, wasOn) = (HatchOpen, LightsOn);

		swing = MathX.Approach( swing, HatchOpen ? 1 : 0, Time.Delta / 0.6f );
		if ( hatch.IsValid() )
		{
			hatch.LocalRotation = ShipData.HatchShut.Rotation * Rotation.FromAxis( Vector3.Left, ShipData.HatchSwing * swing );
			hatchBlock.Enabled = !HatchOpen;
		}
		beam.Enabled = HatchOpen && !Pilot.IsValid();

		bool power = !Has( Part.Electrical ) && flicker > 1;
		foreach ( var (lamp, light) in lamps )
		{
			bool headlight = lamp.Name.Contains( "Headlights" ) || lamp.Name.Contains( "Landinglight" );
			light.Enabled = power && (!headlight || LightsOn && !Has( Part.Headlights ));
		}

		Loop( ref ambient, "ambient", !Has( Part.Electrical ), 0.6f );
		Loop( ref thruster, "thrust", Pushing.Length > 0.1f );
		Loop( ref alarm, "alarm", Damaged );
		// Flashing whether or not anyone is in it.
		warning.Enabled = Damaged && Time.Now % 1 < 0.5f;

		for ( int i = 0; i < flames.Count; i++ )
		{
			var (flame, go) = flames[i];
			burn[i] = MathX.Approach( burn[i], Math.Clamp( Vector3.Dot( Pushing, flame.Push ), 0, 1 ), Time.Delta * 5 );
			go.Enabled = burn[i] > 0.02f;
			// Three metres long at full thrust, whatever size the mesh was made.
			if ( go.Enabled ) go.LocalScale = 3 * Meter / Math.Max( flame.Length, 1 ) * burn[i] * Game.Random.Float( 0.9f, 1.1f );
		}

		if ( seated.IsValid() ) Flying();
		else Aboard();
	}

	/// <summary>The controls, on the pilot's machine.</summary>
	void Flying()
	{
		seated.WorldPosition = SeatPoint - WorldRotation.Up * Meter;
		if ( Input.Down( "attack2" ) )
		{
			freeLook.pitch = Math.Clamp( freeLook.pitch + Input.AnalogLook.pitch, -70, 70 );
			freeLook.yaw = Math.Clamp( freeLook.yaw + Input.AnalogLook.yaw, -110, 110 );
		}
		else
		{
			freeLook = freeLook.LerpTo( default, Time.Delta * 8 );
			look += Input.AnalogLook;
		}
		if ( Input.Pressed( "flashlight" ) ) ToggleLights();
		if ( Input.Pressed( "use" ) && sinceSeated > 0.5f ) Leave();

		DebugOverlay.ScreenText( new Vector2( Screen.Width / 2, Screen.Height - 80 ), Readout(), 16 );
	}

	string Readout()
	{
		var broken = Enum.GetValues<Part>().Where( Has ).Select( p => p.ToString() )
			.Concat( sides.Where( ( _, i ) => (Breached & 1 << i) != 0 ).Select( s => $"{s} hull" ) ).ToArray();
		return $"Fuel {Fuel * 100:0}%" + (broken.Length > 0 ? $"   DAMAGED: {string.Join( ", ", broken )}" : "");
	}

	protected override void OnFixedUpdate()
	{
		if ( seated.IsValid() )
		{
			// Mouse movement since the last step, as a turning speed.
			var turning = new Vector3( 0, look.pitch, look.yaw ) * (MathF.PI / 180 / Time.Delta);
			if ( Input.Down( "run" ) ) turning = new( -turning.z, turning.y, 0 );
			var wish = Input.AnalogMove.WithZ( (Input.Down( "jump" ) ? 1 : 0) - (Input.Down( "duck" ) ? 1 : 0) );
			Steer( seated.GameObject, wish, turning, Input.Down( "reload" ) );
			look = default;
		}
		else if ( Local() is { } player && Damaged && Input.Down( "use" ) && Aim( player, 3 * Meter ) is { } hit )
			Repair( hit, Time.Delta );

		if ( Networking.IsHost ) Fly();
	}

	bool Grounded()
	{
		var rigid = GetComponent<Rigidbody>();
		if ( rigid.Velocity.Length > Meter ) return false;
		var from = WorldTransform.PointToWorld( ShipData.Bounds.Center );
		var reach = ShipData.Bounds.Size.z / 2 + Meter / 2;
		return Scene.Trace.Ray( from, from + Vector3.Down * reach ).IgnoreGameObjectHierarchy( GameObject ).Run().Hit;
	}

	void Fly()
	{
		var rigid = GetComponent<Rigidbody>();
		if ( !rigid.IsValid() ) return;
		// Its own speed from where it has been, which holds however it was thrown about.
		speedBefore = (WorldPosition - lastPosition) / Time.Delta;
		if ( speedBefore.Length > 200 * Meter ) speedBefore = default;
		lastPosition = WorldPosition;
		rigid.Gravity = true;
		rigid.LinearDamping = 0.1f;

		if ( Has( Part.FuelTank ) ) Fuel = Math.Max( Fuel - 0.005f * Time.Delta, 0 );
		if ( Pilot.IsValid() && sinceSteer > 1 ) (move, turn, brake) = (default, default, false);
		if ( !Pilot.IsValid() )
		{
			Pilot = null;
			Pushing = default;
			return;
		}

		var wish = move;
		if ( Fuel <= 0 || Has( Part.LeftThruster ) && Has( Part.RightThruster ) ) wish = default;
		// With one bank gone it can only push toward the other side, and weakly otherwise.
		else if ( Has( Part.LeftThruster ) ) wish = new( wish.x / 2, Math.Min( wish.y, 0 ), wish.z / 2 );
		else if ( Has( Part.RightThruster ) ) wish = new( wish.x / 2, Math.Max( wish.y, 0 ), wish.z / 2 );

		bool landed = Grounded();
		if ( needsIgnition && landed )
		{
			wish = new( 0, 0, Math.Max( wish.z, 0 ) );
			if ( wish.z <= 0 ) igniting = false;
			else if ( !igniting )
			{
				(igniting, sinceIgnition) = (true, 0);
				Ignite();
			}
			if ( !igniting || sinceIgnition < IgnitionTime ) wish = default;
			else needsIgnition = igniting = false;
		}
		else if ( !landed ) needsIgnition = false;

		Pushing = wish;
		if ( wish.Length > 0.1f )
		{
			var push = new Vector3( wish.x * Thrust, wish.y * Thrust, wish.z * (wish.z > 0 ? LiftThrust : Thrust) );
			rigid.ApplyForce( WorldRotation * push * rigid.Mass );
			Fuel = Math.Max( Fuel - wish.Length * 0.0002f * Time.Delta, 0 );
		}
		// Comes to a stop and holds itself up.
		if ( brake && !landed ) rigid.ApplyForce( (-rigid.Velocity * 2 - Scene.PhysicsWorld.Gravity) * rigid.Mass );

		if ( landed ) return;
		var spin = new Vector3( Math.Clamp( turn.x, -TurnSpeed, TurnSpeed ), Math.Clamp( turn.y, -TurnSpeed, TurnSpeed ), Math.Clamp( turn.z, -TurnSpeed, TurnSpeed ) );
		rigid.AngularVelocity = rigid.AngularVelocity.LerpTo( WorldRotation * spin, Time.Delta * 6 );
	}

	static PlayerController Local() => Game.ActiveScene.GetAllComponents<PlayerController>().FirstOrDefault( p => !p.IsProxy );

	/// <summary>Where on the ship someone is looking, if they are.</summary>
	Vector3? Aim( PlayerController player, float reach )
	{
		var from = player.EyePosition;
		var trace = Scene.Trace.Ray( from, from + player.EyeAngles.ToRotation().Forward * reach ).IgnoreGameObjectHierarchy( player.GameObject ).Run();
		return trace.Hit && trace.GameObject.IsValid() && trace.GameObject.Root == GameObject.Root ? trace.HitPosition : null;
	}

	/// <summary>The hatch and its beam, for the player at this machine when they are on foot.</summary>
	void Aboard()
	{
		if ( lifted.IsValid() )
		{
			Lift();
			return;
		}
		if ( !hatch.IsValid() || Pilot.IsValid() || Local() is not { } player || !player.UseInputControls ) return;
		var offset = player.WorldPosition - HatchPoint;
		float up = Vector3.Dot( offset, WorldRotation.Up );
		float across = (offset - WorldRotation.Up * up).Length;
		if ( across > 1.6f * Meter || up < -8 * Meter ) dropped = false;
		if ( dropped || across > 1.3f * Meter || up > -0.5f * Meter || up < -8 * Meter || WorldRotation.Up.z < 0.7f || !player.Body.IsValid() ) return;

		// The beam takes hold and carries them right through.
		lifted = player;
		(liftedFor, liftedFrom) = (0, WorldTransform.PointToLocal( player.WorldPosition ));
		liftMotion = player.Body.MotionEnabled;
		player.Body.MotionEnabled = false;
		if ( player.ColliderObject.IsValid() )
		{
			liftColliders = player.ColliderObject.Enabled;
			player.ColliderObject.Enabled = false;
		}
		SetHatch( true, player.GameObject );
	}

	/// <summary>Up under the hatch, through it, then off to the side of it on to the floor.</summary>
	void Lift()
	{
		var inward = (ShipData.Seat - ShipData.HatchCentre).WithZ( 0 ).Normal;
		var under = ShipData.HatchCentre + Vector3.Down * 1.2f * Meter;
		var over = ShipData.HatchCentre + Vector3.Up * 0.5f * Meter;
		var floor = over + inward * 1.6f * Meter;
		float t = liftedFor;
		var at = t < 0.7f ? Vector3.Lerp( liftedFrom, under, t / 0.7f )
			: t < 1.2f ? Vector3.Lerp( under, over, (t - 0.7f) / 0.5f )
			: Vector3.Lerp( over, floor, Math.Min( (t - 1.2f) / 0.4f, 1 ) );
		lifted.WorldPosition = WorldTransform.PointToWorld( at );
		if ( t < 1.6f && !Pilot.IsValid() ) return;
		var who = lifted.GameObject;
		LetGo();
		SetHatch( false, who );
	}

	void LetGo()
	{
		if ( !lifted.IsValid() ) return;
		lifted.Body.Velocity = default;
		lifted.Body.MotionEnabled = liftMotion;
		if ( lifted.ColliderObject.IsValid() ) lifted.ColliderObject.Enabled = liftColliders;
		lifted = null;
	}

	[Rpc.Host]
	void SetHatch( bool open, GameObject who )
	{
		if ( who.IsValid() && who.WorldPosition.Distance( HatchPoint ) < 10 * Meter ) HatchOpen = open;
	}

	bool IPressable.Press( IPressable.Event e )
	{
		if ( e.Source?.GameObject.Root.GetComponent<PlayerController>() is not { } player ) return false;
		var from = player.EyePosition;
		var forward = player.EyeAngles.ToRotation().Forward;
		// How far the line of sight passes from a point.
		float Miss( Vector3 point ) => (point - from - forward * Math.Max( Vector3.Dot( point - from, forward ), 0 )).Length;
		bool above = Vector3.Dot( from - HatchPoint, WorldRotation.Up ) > 0;

		if ( !Pilot.IsValid() && player.WorldPosition.Distance( SeatPoint ) < 3 * Meter && Miss( SeatPoint ) < 1.5f * Meter )
		{
			Sit( player.GameObject );
			return true;
		}
		if ( hatch.IsValid() && Miss( HatchPoint ) < 1.5f * Meter )
		{
			// Using it from inside is for getting out.
			dropped = above && !HatchOpen;
			SetHatch( !HatchOpen, player.GameObject );
			return true;
		}
		return false;
	}

	[Rpc.Host]
	void Sit( GameObject who )
	{
		if ( Pilot.IsValid() || !who.IsValid() ) return;
		Pilot = who;
		(needsIgnition, igniting, sinceSteer, HatchOpen) = (Grounded(), false, 0, false);
		Seated( who );
	}

	[Rpc.Broadcast( NetFlags.HostOnly )]
	void Seated( GameObject who )
	{
		Play( "buckle" );
		if ( who.GetComponent<PlayerController>() is not { IsProxy: false } player ) return;
		seated = player;
		(sinceSeated, look, freeLook) = (0, default, default);
		(hadInput, hadLook, hadMotion) = (player.UseInputControls, player.UseLookControls, player.Body.MotionEnabled);
		player.UseInputControls = player.UseLookControls = false;
		player.Body.Velocity = default;
		player.Body.MotionEnabled = false;
		if ( player.ColliderObject.IsValid() )
		{
			hadColliders = player.ColliderObject.Enabled;
			player.ColliderObject.Enabled = false;
		}
	}

	[Rpc.Host]
	void Leave()
	{
		if ( !Pilot.IsValid() ) return;
		Pilot = null;
		Pushing = default;
		(move, turn, brake) = (default, default, false);
		Stood();
	}

	[Rpc.Broadcast( NetFlags.HostOnly )]
	void Stood()
	{
		Play( "unbuckle" );
		Restore();
	}

	void Restore()
	{
		if ( !seated.IsValid() ) return;
		(seated.UseInputControls, seated.UseLookControls) = (hadInput, hadLook);
		seated.WorldPosition = SeatPoint - WorldRotation.Forward * Meter - WorldRotation.Up * Meter * 0.8f;
		seated.EyeAngles = new Angles( 0, WorldRotation.Yaw(), 0 );
		seated.Body.Velocity = GetComponent<Rigidbody>() is { } rigid ? rigid.Velocity : default;
		seated.Body.MotionEnabled = hadMotion;
		if ( seated.ColliderObject.IsValid() ) seated.ColliderObject.Enabled = hadColliders;
		seated = null;
	}

	[Rpc.Host]
	void Steer( GameObject who, Vector3 wish, Vector3 turning, bool braking )
	{
		if ( who != Pilot ) return;
		(move, turn, brake, sinceSteer) = (wish, turning, braking, 0);
	}

	[Rpc.Host]
	void ToggleLights() => LightsOn = !LightsOn;

	[Rpc.Broadcast( NetFlags.HostOnly )]
	void Ignite() => Play( "ignition" );

	void ICameraModifier.ModifyCamera( CameraComponent camera, ref CameraView view )
	{
		if ( Scene.Camera != camera || !seated.IsValid() ) return;
		view.Position = SeatPoint + WorldRotation.Up * 0.85f * Meter;
		view.Rotation = WorldRotation * freeLook.ToRotation();
	}

	void ICollisionListener.OnCollisionStart( Collision collision )
	{
		if ( !Networking.IsHost || sinceImpact < 0.4f ) return;
		var other = collision.Other.GameObject;
		if ( other.IsValid() && other.Root.GetComponent<PlayerController>().IsValid() ) return;
		// The engine's figure can be nothing for something that is being swung about, so the ship's own is used too.
		float speed = Math.Max( Math.Abs( collision.Contact.NormalSpeed ), Math.Abs( Vector3.Dot( speedBefore, collision.Contact.Normal ) ) ) / Meter;
		if ( speed < 4 ) return;
		sinceImpact = 0;

		float damage = Math.Clamp( (speed - HurtSpeed) / (WreckSpeed - HurtSpeed), 0, 1 );
		if ( damage > 0 ) damage = Math.Max( damage, 0.2f );
		float chance = speed < HurtSpeed ? 0 : 0.35f + damage * 0.65f;
		Hurt( collision.Contact.Point, damage, chance );
		Impact( damage > 0.5f ? 2 : damage > 0 ? 1 : 0, damage > 0 );
	}

	/// <summary>Weapons and explosions.</summary>
	void IDamageable.OnDamage( in DamageInfo info )
	{
		if ( !Networking.IsHost || info.Damage <= 0 ) return;
		float damage = Math.Min( info.Damage / 150, 1 );
		Hurt( info.Position, damage, Math.Clamp( info.Damage / 80, 0, 1 ) );
		Impact( damage > 0.5f ? 2 : 1, true );
	}

	void Hurt( Vector3 where, float damage, float chance )
	{
		// Which side was hit, by how far out the point is compared to the ship's size.
		var at = WorldTransform.PointToLocal( where ) - ShipData.Bounds.Center;
		var half = ShipData.Bounds.Size / 2;
		var reach = new Vector3( at.x / half.x, at.y / half.y, at.z / half.z );
		var abs = reach.Abs();
		int side = abs.x > abs.y && abs.x > abs.z ? (reach.x > 0 ? 0 : 1) : abs.y > abs.z ? (reach.y > 0 ? 2 : 3) : reach.z > 0 ? 4 : 5;

		if ( damage > 0 )
		{
			integrity[side] = Math.Max( integrity[side] - damage, 0 );
			Breached |= 1 << side;
		}
		if ( Game.Random.Float() >= chance ) return;
		var part = side switch { 2 => Part.LeftThruster, 3 => Part.RightThruster, 4 => Part.FuelTank, 1 => Part.Electrical, _ => Part.Headlights };
		Broken |= (int)part;
		repair[part] = 0;
	}

	[Rpc.Broadcast( NetFlags.HostOnly )]
	void Impact( int weight, bool disrupts )
	{
		Play( weight == 2 ? "impactheavy" : weight == 1 ? "impactdamage" : "impactlight" );
		if ( disrupts ) flicker = 0;
	}

	/// <summary>Works on whatever is damaged, parts first.</summary>
	[Rpc.Host]
	void Repair( Vector3 at, float time )
	{
		if ( at.Distance( WorldTransform.PointToWorld( ShipData.Bounds.Center ) ) > 30 * Meter ) return;
		time = Math.Min( time, 0.1f );
		foreach ( var part in Enum.GetValues<Part>() )
		{
			if ( !Has( part ) ) continue;
			float done = repair.GetValueOrDefault( part ) + time / ComponentRepairTime;
			repair[part] = done;
			if ( done >= 1 ) Broken &= ~(int)part;
			return;
		}
		for ( int i = 0; i < integrity.Length; i++ )
		{
			if ( (Breached & 1 << i) == 0 ) continue;
			integrity[i] = Math.Min( integrity[i] + time / HullRepairTime, 1 );
			if ( integrity[i] >= 1 ) Breached &= ~(1 << i);
			return;
		}
	}

	protected override void OnDisabled()
	{
		LetGo();
		Restore();
		Loop( ref ambient, null, false );
		Loop( ref thruster, null, false );
		Loop( ref alarm, null, false );
	}
}

/// <summary>The ship as the spawn menu makes it.</summary>
internal sealed class ShipPrefab : ResourceLoader<GameMount>
{
	PrefabFile prefab;

	protected override object Load()
	{
		var model = Model.Load( ShipData.Body );
		ShipData.Bounds = model.Bounds;
		var builder = new PrefabBuilder().WithName( Path ).WithMetadata( "Title", "Ship" ).WithMetadata( "Group", Host.Title ).WithMetadata( "PreviewModel", ShipData.Body );
		using ( builder.Scope() )
		{
			Game.ActiveScene.Enabled = false;
			var root = new GameObject( true, "Ship" ) { NetworkMode = NetworkMode.Object };
			root.Tags.Add( "removable" );
			root.AddComponent<Ship>();
			root.AddComponent<ModelCollider>().Model = model;
			var body = root.AddComponent<Rigidbody>();
			body.MassOverride = 3000;
			body.AngularDamping = 2;
		}
		return prefab = builder.Create();
	}

	protected override void Shutdown()
	{
		PrefabBuilder.Destroy( prefab );
		prefab = null;
		base.Shutdown();
	}
}
