namespace Unity.OuterWilds;

/// <summary>Anything that wants to know when the artifact's focused light falls on it, such as the candles to come.</summary>
public interface IArtifactLight : ISceneEvent<IArtifactLight>
{
	void OnArtifactLight( GameObject holder, Vector3 origin, GameObject hit, Vector3 point );
}

/// <summary>The artifact as the game has it: the tree of objects under its lantern, and its sounds.</summary>
internal static class ArtifactData
{
	public readonly record struct Node( string Name, int Parent, Transform Local, string Model );

	/// <summary>Parents come before their children.</summary>
	public static readonly List<Node> Nodes = [];

	/// <summary>How it stands compared to whoever holds it.</summary>
	public static Rotation Orientation = Rotation.Identity;

	public static float SpotAngle = 60, InnerSpotAngle = 30;
	public static Color SpotColor = Green;
	public static Color Green => new( 0x77 / 255f, 0xD6 / 255f, 0x78 / 255f );

	public static readonly Dictionary<string, string> Sounds = [];
	public static readonly string[] SoundNames = ["Conceal", "Unconceal", "Focus", "Unfocus", "Fire Loop"];

	public static void Clear()
	{
		Nodes.Clear();
		Sounds.Clear();
		Orientation = Rotation.Identity;
		(SpotAngle, InnerSpotAngle, SpotColor) = (60, 30, Green);
	}
}

/// <summary>One object of the artifact, as a model in its own space so that it can be moved on its own.</summary>
internal sealed class ArtifactPartLoader( ObjectRef obj ) : ResourceLoader<GameMount>
{
	protected override object Load()
	{
		var builder = Model.Builder.WithName( Path );
		foreach ( var part in ModelSource.PartsOf( Host, SceneNode.Read( obj ) ) )
		{
			var data = new MeshData( Host.Data, part.Mesh );
			for ( int i = 0; i < Math.Min( part.Renderer.Materials.Length, data.SubMeshes.Length ); i++ )
			{
				var vertices = Geometry.Vertices( data, data.SubMeshes[i], System.Numerics.Matrix4x4.Identity );
				var indices = Geometry.Indices( data, data.SubMeshes[i], System.Numerics.Matrix4x4.Identity );
				if ( indices.Length == 0 ) continue;
				var mesh = new Mesh( Host.LoadMaterial( part.Renderer.Materials[i] ) ) { Bounds = BBox.FromPoints( vertices.Select( v => v.Position ) ) };
				mesh.CreateVertexBuffer<Vertex>( vertices.Length, vertices );
				mesh.CreateIndexBuffer( indices.Length, indices );
				builder.AddMesh( mesh );
			}
		}
		return builder.Create();
	}
}

/// <summary>The working artifact: its shutters, lenses, lights and sounds. Whoever holds it says what state it is in.</summary>
[Hide]
public sealed class ArtifactRig : Component
{
	const float Meter = Space.Scale;

	/// <summary>The seconds the shutters and lenses take to move.</summary>
	const float MoveTime = 0.35f;

	internal const float FocusedRange = 34, UnfocusedRange = 10;

	/// <summary>The cone when the lenses are open, in degrees. The prefab only has the focused one.</summary>
	const float UnfocusedAngle = 100;

	[Property] public bool Concealed { get; set; }
	[Property] public bool Focused { get; set; }
	/// <summary>Sits around its own middle, for one lying in the world.</summary>
	[Property] public bool Centered { get; set; }
	public bool Audible { get; set; } = true;
	public bool Lit { get; set; } = true;
	/// <summary>Where the spotlight points, if not the way the lantern faces.</summary>
	public Rotation? Aim { get; set; }

	GameObject body;
	/// <summary>The top of it, where the fingers go.</summary>
	Vector3 handle;
	readonly List<(GameObject Object, Vector3 Scale)> hoods = [];
	readonly List<(GameObject Object, Rotation Focused, Rotation Unfocused)> panels = [];
	SpotLight spot;
	PointLight point;
	SoundHandle loop;
	TimeUntil retry;
	float conceal, focus;
	bool wasConcealed, wasFocused;

	/// <summary>A rotation as Unity's inspector shows it.</summary>
	static Rotation Unity( float x, float y, float z )
	{
		static System.Numerics.Quaternion Around( System.Numerics.Vector3 axis, float degrees ) =>
			System.Numerics.Quaternion.CreateFromAxisAngle( axis, degrees * MathF.PI / 180 );
		// Unity turns around Z, then X, then Y.
		var q = Around( System.Numerics.Vector3.UnitY, y ) * Around( System.Numerics.Vector3.UnitX, x ) * Around( System.Numerics.Vector3.UnitZ, z );
		return Space.Rotate( new Rotation( q.X, q.Y, q.Z, q.W ) );
	}

	static readonly (string Name, float[] Focused, float[] Unfocused)[] lenses =
	[
		("Panel_01", [179.299f, 90.019f, 177.484f], [-180.701f, 90.019f, -107.516f]),
		("Panel_02", [251.299f, 90.059f, 177.428f], [-108.701f, 90.059f, -107.572f]),
		("Panel_03", [-36.701f, 89.976f, -182.502f], [-141.394f, -90.82f, 74.903f]),
		("Panel_04", [35.299f, 89.977f, -182.529f], [-216.94f, -93.86f, 71.055f]),
		("Panel_05", [107.299f, 90.064f, 177.545f], [-254.943f, 96.695f, -98.708f])
	];

	void Build()
	{
		if ( body.IsValid() || ArtifactData.Nodes.Count == 0 ) return;
		body = new GameObject( GameObject, true, "Lantern" );
		body.Flags |= GameObjectFlags.NotSaved | GameObjectFlags.NotNetworked;
		hoods.Clear();
		panels.Clear();

		var objects = new GameObject[ArtifactData.Nodes.Count];
		var places = new Transform[objects.Length];
		BBox? bounds = null;
		for ( int i = 0; i < objects.Length; i++ )
		{
			var node = ArtifactData.Nodes[i];
			var go = objects[i] = new GameObject( node.Parent < 0 ? body : objects[node.Parent], true, node.Name );
			go.LocalTransform = node.Local;
			places[i] = node.Parent < 0 ? node.Local : places[node.Parent].ToWorld( node.Local );
			if ( node.Model is not null && Model.Load( node.Model ) is { IsError: false } model )
			{
				go.AddComponent<ModelRenderer>().Model = model;
				var box = model.Bounds.Transform( places[i] );
				bounds = bounds?.AddBBox( box ) ?? box;
			}

			if ( node.Name is "Hood_Bottom" or "Hood_Top" ) hoods.Add( (go, node.Local.Scale) );
			foreach ( var lens in lenses )
				if ( lens.Name == node.Name )
					panels.Add( (go, Unity( lens.Focused[0], lens.Focused[1], lens.Focused[2] ), Unity( lens.Unfocused[0], lens.Unfocused[1], lens.Unfocused[2] )) );
			if ( node.Name == "PointLight_Lantern" ) point = Glow( go.AddComponent<PointLight>() );
			if ( node.Name == "Spotlight_Lantern" ) spot = Glow( go.AddComponent<SpotLight>() );
		}

		var all = bounds ?? BBox.FromPositionAndSize( Vector3.Zero, 16 );
		handle = new( all.Center.x, all.Center.y, all.Maxs.z - 2 );
		if ( Centered ) body.LocalPosition = -all.Center;

		// It starts as it is, without a sound.
		(wasConcealed, wasFocused) = (Concealed, Focused);
		(conceal, focus) = (Concealed ? 1 : 0, Focused ? 1 : 0);
	}

	static T Glow<T>( T light ) where T : Light
	{
		light.Shadows = false;
		return light;
	}

	/// <summary>Hangs it upright from a hand.</summary>
	public void Hang( Vector3 hand, Rotation facing )
	{
		Build();
		WorldRotation = facing;
		WorldPosition = hand - facing * handle;
	}

	protected override void OnUpdate()
	{
		Build();
		if ( !body.IsValid() ) return;

		if ( Concealed != wasConcealed ) Play( Concealed ? "Conceal" : "Unconceal" );
		if ( Focused != wasFocused ) Play( Focused ? "Focus" : "Unfocus" );
		(wasConcealed, wasFocused) = (Concealed, Focused);
		conceal = MathX.Approach( conceal, Concealed ? 1 : 0, Time.Delta / MoveTime );
		focus = MathX.Approach( focus, Focused ? 1 : 0, Time.Delta / MoveTime );

		// Unity's Y is up, which is Z here.
		foreach ( var (hood, scale) in hoods ) hood.LocalScale = scale.WithZ( MathX.Lerp( 0.3f, 1, conceal ) );
		foreach ( var (panel, near, far) in panels ) panel.LocalRotation = Rotation.Slerp( far, near, focus );

		float level = Lit ? 1 - conceal : 0;
		if ( point.IsValid() ) Shine( point, ArtifactData.Green, 3, level );
		if ( point.IsValid() ) point.Radius = 0.6f * Meter * level;
		if ( spot.IsValid() )
		{
			Shine( spot, ArtifactData.SpotColor, 1.5f, level );
			spot.Radius = MathX.Lerp( UnfocusedRange, FocusedRange, focus ) * Meter * level;
			// The prefab's inner to outer proportion is kept as the cone widens.
			float angle = MathX.Lerp( UnfocusedAngle, ArtifactData.SpotAngle, focus );
			spot.ConeOuter = angle / 2;
			spot.ConeInner = angle / 2 * ArtifactData.InnerSpotAngle / Math.Max( ArtifactData.SpotAngle, 1 );
			if ( Aim is { } aim ) spot.WorldRotation = aim;
		}

		Hum();
	}

	static void Shine( Light light, Color color, float intensity, float level )
	{
		var linear = color.ToLinear();
		light.Enabled = level > 0.01f;
		light.LightColor = new Color( linear.x, linear.y, linear.z ) * intensity * level;
		var attenuation = 10000 / (Meter * Meter);
		if ( light is PointLight p ) p.Attenuation = attenuation;
		if ( light is SpotLight s ) s.Attenuation = attenuation;
	}

	/// <summary>The fire, which never stops and is quieter behind the shutters.</summary>
	void Hum()
	{
		if ( !Audible ) return;
		if ( (!loop.IsValid() || loop.IsStopped) && retry )
		{
			retry = 1;
			loop = Play( "Fire Loop" );
		}
		if ( loop.IsValid() ) loop.Volume = MathX.Lerp( 0.5f, 0.1f, conceal );
	}

	SoundHandle Play( string name )
	{
		if ( !Audible || !ArtifactData.Sounds.TryGetValue( name, out var path ) || SoundFile.Load( path ) is not { } file ) return null;
		var sound = Sound.PlayFile( file );
		if ( !sound.IsValid() ) return null;
		sound.Parent = GameObject;
		sound.FollowParent = true;
		sound.Position = WorldPosition;
		sound.Distance = 50 * Meter;
		// Between a straight line and a logarithmic curve.
		sound.Falloff = new Curve( new( 0, 1 ), new( 0.25f, 0.55f ), new( 0.5f, 0.3f ), new( 0.75f, 0.13f ), new( 1, 0 ) );
		return sound;
	}

	protected override void OnDisabled()
	{
		loop?.Stop( 0.1f );
		loop = null;
	}
}

/// <summary>The artifact in a player's hands. Attack 1 focuses the lenses and attack 2 closes the shutters.</summary>
[Title( "Artifact" )]
public sealed class ArtifactWeapon : BaseCombatWeapon
{
	[Sync] public bool Concealed { get; set; }
	[Sync] public bool Focused { get; set; }

	/// <summary>The one that shows while nobody holds it.</summary>
	[Property] public ArtifactRig Dropped { get; set; }

	/// <summary>Where the first person hand is, compared to the camera.</summary>
	[Property] public Vector3 ViewOffset { get; set; } = new( 30, -13, -3 );

	/// <summary>Set by whatever is working the lenses for the holder.</summary>
	internal bool? ForcedFocus { get; set; }

	ArtifactRig held, view;
	TimeUntil nextBeam;

	public ArtifactWeapon()
	{
		DisplayName = "Artifact";
		UsesAmmo = false;
		HoldType = "holditem";
		Handedness = WeaponHandedness.Right;
	}

	protected override void Think()
	{
		Concealed = Input.Down( "attack2" );
		Focused = !Concealed && Input.Down( "attack1" );
	}

	protected override bool WantsPrimaryAttack() => false;
	protected override bool WantsSecondaryAttack() => false;
	protected override bool WantsReload() => false;

	protected override void CreateWorldModel()
	{
		DestroyWorldModel();
		if ( HolderRenderer is not { } renderer ) return;
		WorldModel = new GameObject( renderer.GameObject, true, "Artifact" );
		WorldModel.Flags |= GameObjectFlags.NotSaved | GameObjectFlags.NotNetworked;
		held = WorldModel.AddComponent<ArtifactRig>();
	}

	protected override void CreateViewModel()
	{
		if ( ViewModel.IsValid() || IsProxy || Holder is not PlayerController ) return;
		ViewModel = new GameObject( GameObject, true, "Artifact view model" );
		ViewModel.Flags |= GameObjectFlags.NotSaved | GameObjectFlags.NotNetworked | GameObjectFlags.Absolute;
		ViewModel.Tags.Add( "firstperson", "viewmodel" );
		view = ViewModel.AddComponent<ArtifactRig>();
		// The one in the world makes the sounds, for everybody.
		view.Audible = false;
	}

	protected override void OnUpdate()
	{
		base.OnUpdate();
		if ( Dropped.IsValid() ) Dropped.GameObject.Enabled = !IsHeld;
		if ( !IsHeld ) return;
		if ( !IsProxy && ForcedFocus is { } forced ) (Concealed, Focused) = (false, forced);
		foreach ( var rig in new[] { held, view } )
		{
			if ( !rig.IsValid() ) continue;
			(rig.Concealed, rig.Focused) = (Concealed, Focused);
		}
		if ( Focused && !Concealed && nextBeam )
		{
			nextBeam = 0.1f;
			Beam();
		}
	}

	protected override void OnPreRender()
	{
		base.OnPreRender();
		if ( !IsHeld ) return;
		var aim = AimRay;
		var rotation = Rotation.LookAt( aim.Forward );

		bool firstPerson = view.IsValid() && Scene.Camera.IsValid() && !Scene.Camera.RenderExcludeTags.Has( "firstperson" );
		if ( view.IsValid() )
		{
			view.GameObject.Enabled = firstPerson;
			if ( firstPerson )
			{
				var camera = Scene.Camera.WorldTransform;
				view.Hang( camera.PointToWorld( ViewOffset ), Rotation.FromYaw( camera.Rotation.Yaw() ) );
				view.Aim = rotation;
			}
		}

		if ( !held.IsValid() ) return;
		var hand = HolderRenderer is { } renderer && renderer.TryGetBoneTransform( "hold_r", out var bone )
			? bone.Position
			: WorldPosition + Vector3.Up * 40;
		held.Hang( hand, Rotation.FromYaw( rotation.Yaw() ) );
		held.Aim = rotation;
		held.Lit = !firstPerson;
	}

	/// <summary>Tells whatever the focused light falls on.</summary>
	void Beam()
	{
		var aim = AimRay;
		var holder = GameObject.Root;
		float range = ArtifactRig.FocusedRange * Space.Scale;
		var trace = Scene.Trace.Ray( aim.Position, aim.Position + aim.Forward * range ).IgnoreGameObjectHierarchy( holder ).Run();
		if ( trace.Hit && trace.GameObject.IsValid() )
			ISceneEvent<IArtifactLight>.Post( x => x.OnArtifactLight( holder, aim.Position, trace.GameObject, trace.HitPosition ) );

		if ( !Networking.IsHost ) return;
		bool Reaches( Vector3 point, GameObject target )
		{
			var to = point - aim.Position;
			if ( to.Length > range || Vector3.GetAngle( aim.Forward, to ) > ArtifactData.SpotAngle / 2 ) return false;
			var sight = Scene.Trace.Ray( aim.Position, point ).IgnoreGameObjectHierarchy( holder ).Run();
			return !sight.Hit || sight.HitPosition.Distance( point ) < 16 || sight.GameObject.IsValid() && sight.GameObject.Root == target.Root;
		}

		foreach ( var bird in Scene.GetAllComponents<GhostbirdNpc>().ToArray() )
			if ( Reaches( bird.Head, bird.GameObject ) ) bird.Lit( aim.Position );
		foreach ( var target in Scene.GetAllComponents<LanternTarget>().ToArray() )
			if ( Reaches( target.LightPoint, target.GameObject ) ) target.Hit( holder );
	}
}

/// <summary>The artifact as the weapons tab spawns it.</summary>
internal sealed class ArtifactPrefab : ResourceLoader<GameMount>
{
	PrefabFile prefab;

	protected override object Load()
	{
		var builder = new PrefabBuilder().WithName( Path ).WithMetadata( "Title", "Artifact" ).WithMetadata( "Group", Host.Title );
		if ( ArtifactData.Nodes.FirstOrDefault( n => n.Name == "artifact_geo" ).Model is { } preview ) builder.WithMetadata( "PreviewModel", preview );
		using ( builder.Scope() )
		{
			Game.ActiveScene.Enabled = false;
			var root = new GameObject( true, "Artifact" ) { NetworkMode = NetworkMode.Object };
			root.Tags.Add( "removable" );
			var weapon = root.AddComponent<ArtifactWeapon>();
			root.AddComponent<BoxCollider>().Scale = new( 16, 16, 30 );
			root.AddComponent<Rigidbody>();
			var dropped = new GameObject( root, true, "Dropped" ).AddComponent<ArtifactRig>();
			dropped.Centered = true;
			weapon.Dropped = dropped;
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
