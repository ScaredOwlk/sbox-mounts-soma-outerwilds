namespace Unity.OuterWilds;

/// <summary>Something the artifact's focused light does things to.</summary>
public abstract class LanternTarget : Component
{
	public abstract Vector3 LightPoint { get; }
	/// <summary>The focused beam is on it. Only the host is told.</summary>
	public abstract void Hit( GameObject holder );

	/// <summary>Which of the game's prefabs it is.</summary>
	[Property] public string Kind { get; set; }

	const float Attenuation = 10000 / (Space.Scale * Space.Scale);

	/// <summary>The prefab's objects by name, made the first time they're needed.</summary>
	protected Dictionary<string, GameObject> Objects { get; private set; }

	protected bool Build()
	{
		if ( Objects is not null ) return true;
		if ( Kind is null || !EntityData.Prefabs.TryGetValue( Kind, out var nodes ) ) return false;
		Objects = new( StringComparer.OrdinalIgnoreCase );
		var made = new GameObject[nodes.Count];
		for ( int i = 0; i < made.Length; i++ )
		{
			var node = nodes[i];
			var go = made[i] = new GameObject( node.Parent < 0 ? GameObject : made[node.Parent], true, node.Name );
			go.Flags |= GameObjectFlags.NotSaved | GameObjectFlags.NotNetworked;
			go.LocalTransform = node.Local;
			Objects.TryAdd( node.Name, go );
			if ( node.Model is null || Model.Load( node.Model ) is not { IsError: false } model ) continue;
			if ( model.BoneCount > 0 )
			{
				var renderer = go.AddComponent<SkinnedModelRenderer>();
				renderer.Model = model;
				renderer.UseAnimGraph = false;
			}
			else go.AddComponent<ModelRenderer>().Model = model;
		}
		Built();
		return true;
	}

	protected virtual void Built() { }

	protected GameObject Find( string part ) => Objects.FirstOrDefault( o => o.Key.Contains( part, StringComparison.OrdinalIgnoreCase ) ).Value;

	protected static PointLight AddLight( GameObject go, float meters )
	{
		var light = go.AddComponent<PointLight>();
		light.Radius = meters * Space.Scale;
		light.Attenuation = Attenuation;
		light.Shadows = false;
		light.Enabled = false;
		return light;
	}

	protected static void Shine( PointLight light, Color color, float intensity )
	{
		if ( !light.IsValid() ) return;
		var linear = color.ToLinear();
		light.Enabled = intensity > 0.01f;
		light.LightColor = new Color( linear.x, linear.y, linear.z ) * intensity;
	}

	protected SoundHandle Play( string name, Vector3 position )
	{
		if ( !EntityData.Sounds.TryGetValue( name, out var path ) || SoundFile.Load( path ) is not { } file ) return null;
		var sound = Sound.PlayFile( file );
		if ( !sound.IsValid() )
		{
			Log.Warning( $"[entities] couldn't play {path}" );
			return null;
		}
		sound.Position = position;
		// Loud close by and still heard well away; the default curve dies off within a few steps.
		sound.Volume = 2;
		sound.Distance = 80 * Space.Scale;
		sound.Falloff = new Curve( new( 0, 1 ), new( 0.15f, 0.9f ), new( 0.4f, 0.55f ), new( 0.7f, 0.25f ), new( 1, 0 ) );
		return sound;
	}
}

/// <summary>A dream world candle. It starts out, the focused artifact lights it, and pressing use on it puts it out.</summary>
[Title( "Dream Candle" )]
public sealed class DreamCandle : LanternTarget, Component.IPressable
{
	const float Intensity = 0.66f, FadeTime = 1.2f;

	/// <summary>The seconds between the puff and the sound of it going out.</summary>
	const float PuffTime = 0.35f;

	[Sync( SyncFlags.FromHost )] public bool Burning { get; set; }

	PointLight light;
	float level;
	int shown = -1;
	TimeSince snuffed = 100;
	TimeUntil hiss;
	int pending;

	float Range => Kind switch
	{
		EntityData.SmallCandle => 6.5f,
		EntityData.SingleCandle => 4,
		_ => 9
	};

	public override Vector3 LightPoint => Objects is not null && Find( "Flame" ) is { } flame ? flame.WorldPosition : WorldPosition + Vector3.Up * 8;

	protected override void Built()
	{
		var holder = Find( "PointLight_Candle" );
		if ( holder is null )
		{
			holder = new GameObject( GameObject, true, "Light" );
			holder.Flags |= GameObjectFlags.NotSaved | GameObjectFlags.NotNetworked;
			holder.WorldPosition = LightPoint;
		}
		light = AddLight( holder, Range );
		shown = -1;
	}

	protected override void OnUpdate()
	{
		if ( !Build() ) return;
		if ( pending != 0 && hiss )
		{
			Play( $"Candle Extinguishing Test Variation {pending}", LightPoint );
			pending = 0;
		}

		level = MathX.Approach( level, Burning ? 1 : 0, Time.Delta / FadeTime );
		Shine( light, new Color( 1, 0xE5 / 255f, 0xAE / 255f ), Intensity * level );

		// The glow goes in steps, each with its own material.
		int step = (int)MathF.Ceiling( level * EntityData.GlowSteps );
		if ( step == shown ) return;
		shown = step;
		foreach ( var (name, go) in Objects )
		{
			if ( name.Contains( "Flame", StringComparison.OrdinalIgnoreCase ) ) go.Enabled = step > 0;
			if ( EntityData.Glows.TryGetValue( $"{Kind}/{name}", out var ramp ) && go.GetComponent<ModelRenderer>( true ) is { } renderer )
				renderer.MaterialOverride = Material.Load( ramp[step] );
		}
	}

	public override void Hit( GameObject holder )
	{
		// Not straight back on by the beam that is still there.
		if ( Burning || snuffed < 2 ) return;
		Burning = true;
		Ignite( Game.Random.Next( 2 ) );
	}

	bool IPressable.CanPress( IPressable.Event e ) => Burning;

	bool IPressable.Press( IPressable.Event e )
	{
		if ( !Burning ) return false;
		Extinguish();
		return true;
	}

	[Rpc.Host]
	void Extinguish()
	{
		if ( !Burning ) return;
		Burning = false;
		snuffed = 0;
		Snuff( 1 + Game.Random.Next( 4 ), Game.Random.Next( 2 ) == 0 ? 4 : 6 );
	}

	[Rpc.Broadcast( NetFlags.HostOnly )]
	void Ignite( int variation ) => Play( $"Dreamworld Candle Lighting Test Variation {(variation == 0 ? 2 : 6)}", LightPoint );

	[Rpc.Broadcast( NetFlags.HostOnly )]
	void Snuff( int puff, int variation )
	{
		Play( $"mallowpuff{puff}", LightPoint );
		(pending, hiss) = (variation, PuffTime);
	}
}

/// <summary>
/// A grapple totem. Focus the artifact on it from far enough away and the view closes in on it, then the player is drawn up to it
/// while the view widens back out.
/// </summary>
[Title( "Grapple Totem" )]
public sealed class GrappleTotem : LanternTarget, ICameraModifier
{
	const float Meter = Space.Scale;
	const float ArrivalDistance = 5 * Meter, ActivationDistance = 10 * Meter;
	const float LookTime = 0.4f, ZoomTime = 0.5f, PullTime = 1.2f;
	/// <summary>How far to either side of straight ahead it can be used from, and which way its front is.</summary>
	const float FrontAngle = 60, FrontYaw = 0;
	/// <summary>Where in the totem's animation the second sound starts.</summary>
	const float SecondSound = 65f / 114;

	PointLight light;
	SkinnedModelRenderer skeleton;
	string clip;
	float glow;

	bool running, animating, zoomed, pulling, heard;
	TimeSince started;
	TimeSince sinceUsed = 100;

	/// <summary>Who it has, on every machine.</summary>
	GameObject grabbed;

	// Only on the machine of the one being pulled.
	PlayerController player;
	ArtifactWeapon lens;
	bool hadInput, hadLook, hadMotion, hadColliders;
	Vector3 eyeOffset, towards;
	float view, fov, halfWidth, startFov, distance;

	int ICameraModifier.CameraOrder => 300;

	public override Vector3 LightPoint => Objects is not null && (Find( "LightDetector" ) ?? Find( "GrapplePoint" )) is { } point
		? point.WorldPosition
		: WorldPosition + Vector3.Up * 2 * Meter;

	protected override void Built()
	{
		if ( Objects.TryGetValue( "Light", out var holder ) ) light = AddLight( holder, 6 );
		skeleton = GameObject.GetComponentInChildren<SkinnedModelRenderer>();
		if ( !skeleton.IsValid() ) return;
		var names = skeleton.Model.AnimationNames;
		clip = names.FirstOrDefault( n => n.Contains( "grapple_totem", StringComparison.OrdinalIgnoreCase ) ) ?? names.FirstOrDefault();
		if ( clip is null ) return;
		// It waits on the first frame.
		skeleton.Sequence.Name = clip;
		skeleton.Sequence.Looping = false;
		skeleton.Sequence.Time = 0;
		skeleton.PlaybackRate = 0;
	}

	bool InFront( Vector3 from )
	{
		var front = Rotation.FromYaw( WorldRotation.Yaw() + FrontYaw ).Forward;
		var to = (from - LightPoint).WithZ( 0 );
		return !to.IsNearZeroLength && Vector3.GetAngle( front, to ) <= FrontAngle;
	}

	public override void Hit( GameObject holder )
	{
		if ( running || sinceUsed < LookTime + ZoomTime + PullTime + 1 ) return;
		if ( holder.GetComponent<PlayerController>() is not { } who ) return;
		// Only one thing can have hold of them at a time.
		if ( !who.UseInputControls || Scene.GetAllComponents<GrappleTotem>().Any( t => t.running && t.grabbed == holder ) ) return;
		if ( Scene.GetAllComponents<GhostbirdNpc>().Any( bird => bird.Carried == holder ) ) return;
		if ( who.EyePosition.Distance( LightPoint ) < ActivationDistance || !InFront( who.EyePosition ) ) return;
		sinceUsed = 0;
		Begin( holder );
	}

	/// <summary>Lets go of someone, if it has them.</summary>
	internal void Release( GameObject who )
	{
		if ( running && grabbed == who ) End();
	}

	[Rpc.Broadcast( NetFlags.HostOnly )]
	void Begin( GameObject who )
	{
		End();
		if ( !Build() || !who.IsValid() ) return;
		grabbed = who;
		(running, zoomed, pulling, heard, animating, started) = (true, false, false, false, false, 0);

		if ( who.GetComponent<PlayerController>() is not { IsProxy: false } local ) return;
		lens = who.GetComponentInChildren<ArtifactWeapon>();
		player = local;
		(hadInput, hadLook, hadMotion) = (player.UseInputControls, player.UseLookControls, player.Body.MotionEnabled);
		player.UseInputControls = player.UseLookControls = false;
		player.Body.Velocity = default;
		player.Body.MotionEnabled = false;
		if ( player.ColliderObject.IsValid() )
		{
			hadColliders = player.ColliderObject.Enabled;
			player.ColliderObject.Enabled = false;
		}
		eyeOffset = player.EyePosition - player.WorldPosition;
		fov = view;
		Focus( true );
	}

	void Focus( bool? focused )
	{
		if ( lens.IsValid() ) lens.ForcedFocus = focused;
	}

	static float Half( float degrees ) => MathF.Tan( degrees * MathF.PI / 360 );
	static float Ease( float t ) => t * t * (3 - 2 * t);

	protected override void OnUpdate()
	{
		if ( !Build() ) return;
		glow = MathX.Approach( glow, running && started > LookTime ? 1 : 0, Time.Delta / (running ? ZoomTime : 1) );
		Shine( light, Color.White, 0.6f * glow );

		if ( animating && !heard && skeleton.IsValid() && skeleton.Sequence.Time >= skeleton.Sequence.Duration * SecondSound )
		{
			heard = true;
			Play( "Grapple Totem Zoom Out Louder", LightPoint );
		}
		if ( !running ) return;
		// Given up if they are gone, or have put the artifact away.
		if ( !grabbed.IsValid() || player.IsValid() && !(lens.IsValid() && lens.Active) )
		{
			End();
			return;
		}

		if ( !zoomed && started > LookTime )
		{
			zoomed = true;
			Play( "Grapple Totem Zoom In", LightPoint );
			if ( skeleton.IsValid() && clip is not null )
			{
				skeleton.Sequence.Name = clip;
				skeleton.Sequence.Time = 0;
				skeleton.PlaybackRate = 1;
				animating = true;
			}
			if ( player.IsValid() )
			{
				// A frame around the totem as wide as the view will be on arrival, which is what it closes in to.
				halfWidth = ArrivalDistance * MathF.Tan( view * 0.4f * MathF.PI / 180 );
				distance = player.EyePosition.Distance( LightPoint );
				towards = (LightPoint - player.EyePosition).Normal;
				startFov = MathF.Atan2( halfWidth, distance ) * 360 / MathF.PI;
			}
		}

		float zoom = Math.Clamp( (started - LookTime) / ZoomTime, 0, 1 );
		float pull = Math.Clamp( (started - LookTime - ZoomTime) / PullTime, 0, 1 );
		if ( player.IsValid() )
		{
			var aim = Rotation.LookAt( (LightPoint - player.EyePosition).Normal ).Angles();
			if ( pull <= 0 ) player.EyeAngles = Rotation.Slerp( player.EyeAngles.ToRotation(), aim.ToRotation(), Time.Delta * 12 ).Angles();
			if ( zoomed && pull <= 0 ) fov = MathX.Lerp( view, startFov, Ease( zoom ) );
			if ( zoomed && pull > 0 )
			{
				pulling = true;
				fov = MathX.Lerp( startFov, view, Ease( pull ) );
				// The totem stays the same size on screen as the view widens, by coming closer.
				var eye = LightPoint - towards * (halfWidth / Half( fov ));
				player.WorldPosition = eye - eyeOffset;
				Focus( pull < 0.5f ? true : false );
			}
			else if ( !zoomed ) fov = view;
		}

		if ( started > LookTime + ZoomTime + PullTime ) End();
	}

	void ICameraModifier.ModifyCamera( CameraComponent camera, ref CameraView current )
	{
		if ( Scene.Camera != camera ) return;
		view = current.FieldOfView;
		if ( running && player.IsValid() && fov > 0 ) current.FieldOfView = fov;
	}

	void End()
	{
		running = false;
		if ( player.IsValid() )
		{
			Focus( null );
			(player.UseInputControls, player.UseLookControls) = (hadInput, hadLook);
			player.Body.Velocity = default;
			player.Body.MotionEnabled = hadMotion;
			if ( player.ColliderObject.IsValid() ) player.ColliderObject.Enabled = hadColliders;
		}
		(player, lens, grabbed, fov) = (null, null, null, 0);
	}

	protected override void OnDisabled()
	{
		End();
		(glow, animating) = (0, false);
	}
}

internal static class EntityData
{
	public const string SmallCandle = "Prefab_IP_DreamCandle_Ground_Small", Candle = "Prefab_IP_DreamCandle",
		SingleCandle = "Prefab_IP_DreamCandle_Ground_Single", Totem = "Prefab_IP_GrappleTotem";

	public static readonly Dictionary<string, List<ArtifactData.Node>> Prefabs = [];
	/// <summary>The size of the copy that each prefab was read from.</summary>
	static readonly Dictionary<string, Vector3> scales = [];
	/// <summary>The materials of the parts that glow, from out to full, by prefab and object.</summary>
	public static readonly Dictionary<string, string[]> Glows = [];
	public const int GlowSteps = 8;
	public static readonly Dictionary<string, string> Sounds = [];
	public static readonly string[] SoundNames = ["Dreamworld Candle Lighting Test Variation 2", "Dreamworld Candle Lighting Test Variation 6",
		"Grapple Totem Zoom In", "Grapple Totem Zoom Out Louder", "mallowpuff1", "mallowpuff2", "mallowpuff3", "mallowpuff4",
		"Candle Extinguishing Test Variation 4", "Candle Extinguishing Test Variation 6"];

	public static void Clear()
	{
		Prefabs.Clear();
		scales.Clear();
		Glows.Clear();
		Sounds.Clear();
	}

	/// <summary>"Prefab_IP_DreamCandle (3)" without its number.</summary>
	static string Plain( string name )
	{
		int end = name.LastIndexOf( " (", StringComparison.Ordinal );
		return end > 0 && name.EndsWith( ')' ) ? name[..end] : name;
	}

	/// <summary>A box around everything in a prefab, and the model that makes up the most of it.</summary>
	public static BBox Bounds( string kind, out string preview )
	{
		var nodes = Prefabs[kind];
		BBox? bounds = null;
		var places = new Transform[nodes.Count];
		preview = null;
		float largest = 0;
		for ( int i = 0; i < places.Length; i++ )
		{
			var node = nodes[i];
			places[i] = node.Parent < 0 ? node.Local : places[node.Parent].ToWorld( node.Local );
			if ( node.Model is null || Model.Load( node.Model ) is not { IsError: false } model ) continue;
			var box = model.Bounds.Transform( places[i] );
			bounds = bounds?.AddBBox( box ) ?? box;
			if ( box.Size.Length > largest ) (largest, preview) = (box.Size.Length, node.Model);
		}
		return bounds ?? BBox.FromPositionAndSize( Vector3.Zero, 16 );
	}

	/// <summary>The working object, without the physics that a spawned one has.</summary>
	public static GameObject Create( string kind, string title )
	{
		var root = new GameObject( true, title ) { NetworkMode = NetworkMode.Object };
		LanternTarget target = kind == Totem ? root.AddComponent<GrappleTotem>() : root.AddComponent<DreamCandle>();
		target.Kind = kind;
		var bounds = Bounds( kind, out _ );
		var collider = root.AddComponent<BoxCollider>();
		collider.Center = bounds.Center;
		collider.Scale = bounds.Size;
		return root;
	}

	/// <summary>Puts a working candle or totem where a level has one. It stays fixed, as the level's did.</summary>
	public static bool Place( SceneNode node )
	{
		var kind = Plain( node.Name );
		if ( kind is not (SmallCandle or Candle or SingleCandle or Totem) || !Prefabs.ContainsKey( kind ) ) return false;
		node.World.TryDecompose( out var place );
		var root = Create( kind, node.Name );
		var sample = scales.GetValueOrDefault( kind, Vector3.One );
		// A part of a level has its nodes moved already.
		root.WorldTransform = new( place.Position, place.Rotation,
			new Vector3( place.Scale.x / sample.x, place.Scale.y / sample.y, place.Scale.z / sample.z ) );
		return true;
	}

	/// <summary>Looks for one of each prefab among the objects of the levels.</summary>
	static Dictionary<string, ObjectRef> FindPrefabs( GameMount mount )
	{
		var wanted = new HashSet<string>( StringComparer.OrdinalIgnoreCase ) { SmallCandle, Candle, SingleCandle, Totem, ShipData.Name };
		foreach ( var (name, _) in SimpleShipData.Kinds ) wanted.Add( name );
		var found = new Dictionary<string, ObjectRef>();
		var settings = mount.Data.File( "globalgamemanagers" ).All( ClassId.BuildSettings ).First().Open();
		int levels = settings.Array( settings.String ).Length;
		var files = Enumerable.Range( 0, levels ).Select( i => $"level{i}" )
			.Concat( Enumerable.Range( 0, levels ).Select( i => $"sharedassets{i}.assets" ) ).Append( "resources.assets" );
		foreach ( var path in files )
		{
			if ( wanted.Count == 0 ) break;
			if ( mount.Data.File( path ) is not { } file ) continue;
			using var scan = file.Scan();
			foreach ( var obj in file.All( ClassId.GameObject ) )
			{
				var reader = obj.Open();
				reader.SkipArray( 12 ); // components
				reader.Skip( 4 ); // layer
				var name = Plain( reader.String() );
				if ( wanted.Remove( name ) ) found[name] = obj;
			}
		}
		foreach ( var name in wanted ) Log.Warning( $"[entities] no {name} found" );
		return found;
	}

	public static void Register( GameMount mount, MountContext context )
	{
		foreach ( var (kind, obj) in FindPrefabs( mount ) )
		{
			try
			{
				if ( kind == ShipData.Name )
				{
					ShipData.Register( mount, context, obj );
					continue;
				}
				if ( SimpleShipData.Kinds.Any( k => k.Object == kind ) )
				{
					SimpleShipData.Register( mount, context, kind, obj );
					continue;
				}
				Read( mount, context, kind, SceneNode.Read( obj ) );
			}
			catch ( Exception e )
			{
				Log.Warning( $"[entities] couldn't read {kind}: {e.Message}" );
				continue;
			}
			var prefab = new EntityPrefab( kind, Title( kind ) );
			prefab.Tags.Add( "item" );
			context.Add( ResourceType.PrefabFile, $"entities/items/{Title( kind ).ToLowerInvariant().Replace( ' ', '_' )}", prefab );
		}
	}

	static string Title( string kind ) => kind switch
	{
		SmallCandle => "Dream Candles Small",
		SingleCandle => "Dream Candle Single",
		Candle => "Dream Candle",
		_ => "Grapple Totem"
	};

	static void Read( GameMount mount, MountContext context, string kind, SceneNode root )
	{
		var nodes = Prefabs[kind] = [];
		var folder = $"entities/{Title( kind ).ToLowerInvariant().Replace( ' ', '_' )}";
		var lower = ModelSource.LowerLods( root );
		root.World.TryDecompose( out var size );
		scales[kind] = size.Scale;

		static SceneNode Animated( SceneNode node ) =>
			node.Component( ClassId.Animator ) is { IsNull: false } animator && !AnimatorData.Read( animator ).Controller.IsNull
				? node
				: node.Children.Select( Animated ).FirstOrDefault( n => n is not null );
		var animated = kind == Totem ? Animated( root ) : null;

		var waiting = new Stack<(SceneNode Node, int Parent)>();
		foreach ( var child in root.Children ) waiting.Push( (child, -1) );
		while ( waiting.TryPop( out var next ) )
		{
			var (node, parent) = next;
			node.Local.TryDecompose( out var local );
			if ( parent < 0 ) (local.Position, local.Scale) = (local.Position * size.Scale, local.Scale * size.Scale);

			if ( animated is not null && node.Object == animated.Object && System.Numerics.Matrix4x4.Invert( root.World, out var inverse ) )
			{
				// One skinned model for everything that the animator moves. Its scale is already in it.
				(node.World * inverse).TryDecompose( out var place );
				var loader = new ModelLoader( node.Object, ResourceIndex.Kind.Character, default );
				context.Add( ResourceType.Model, $"{folder}/animated.vmdl", loader );
				var offset = new Transform( place.Position * size.Scale, place.Rotation );
				nodes.Add( new( node.Name, -1, offset, loader.Path ) );
				continue;
			}

			string model = null;
			if ( EntityPartLoader.Renderers( node ).Any( r => !lower.Contains( r.Self ) ) )
			{
				var part = new EntityPartLoader( node.Object );
				context.Add( ResourceType.Model, $"{folder}/{nodes.Count}.vmdl", part );
				model = part.Path;
			}

			if ( new[] { "Wax", "Wick", "Flame" }.Any( w => node.Name.Contains( w, StringComparison.OrdinalIgnoreCase ) )
				&& EntityPartLoader.Renderers( node ).FirstOrDefault() is { Materials.Length: > 0 } glows )
			{
				var ramp = new string[GlowSteps + 1];
				for ( int step = 0; step <= GlowSteps; step++ )
				{
					var loader = new GlowLoader( glows.Materials[0], step / (float)GlowSteps );
					context.Add( ResourceType.Material, $"{folder}/glow_{nodes.Count}_{step}.vmat", loader );
					ramp[step] = loader.Path;
				}
				Glows[$"{kind}/{node.Name}"] = ramp;
			}

			int index = nodes.Count;
			nodes.Add( new( node.Name, parent, local, model ) );
			foreach ( var child in node.Children ) waiting.Push( (child, index) );
		}
		Log.Info( $"[entities] {kind}: {string.Join( ", ", nodes.Select( n => n.Model is null ? n.Name : $"{n.Name}*" ) )}" );
	}
}

/// <summary>One object of a prefab in its own space. The game turns some renderers on as it goes, so they're all included.</summary>
internal sealed class EntityPartLoader( ObjectRef obj ) : ResourceLoader<GameMount>
{
	public static IEnumerable<RendererData> Renderers( SceneNode node )
	{
		foreach ( var component in node.Components )
			if ( component.Class is ClassId.MeshRenderer or ClassId.SkinnedMeshRenderer && new RendererData( component ) is { ShadowsOnly: false } renderer )
				yield return renderer;
	}

	protected override object Load()
	{
		var node = SceneNode.Read( obj );
		var builder = Model.Builder.WithName( Path );
		foreach ( var renderer in Renderers( node ) )
		{
			var source = renderer.SkinnedMesh;
			if ( renderer.Self.Class == ClassId.MeshRenderer && node.Component( ClassId.MeshFilter ) is { IsNull: false } filter )
			{
				var reader = filter.Open();
				reader.Reference();
				source = reader.Reference();
			}
			if ( Host.StreamedMesh( node ) is { IsNull: false } streamed ) source = streamed;
			if ( source.IsNull || source.Class != ClassId.Mesh ) continue;

			// A level bakes its still objects into shared meshes, in the space of the batch.
			var place = System.Numerics.Matrix4x4.Identity;
			if ( renderer.IsBatched && System.Numerics.Matrix4x4.Invert( node.World, out var inverse ) )
				place = (renderer.BatchRoot.IsNull ? System.Numerics.Matrix4x4.Identity : SceneNode.Read( renderer.BatchRoot.Open().Reference() ).World) * inverse;

			var data = new MeshData( Host.Data, source );
			int count = renderer.IsBatched ? renderer.SubMeshCount : data.SubMeshes.Length;
			for ( int i = 0; i < Math.Min( renderer.Materials.Length, count ); i++ )
			{
				var surface = data.SubMeshes[renderer.FirstSubMesh + i];
				var vertices = Geometry.Vertices( data, surface, place );
				var indices = Geometry.Indices( data, surface, place );
				if ( indices.Length == 0 ) continue;
				var mesh = new Mesh( Host.LoadMaterial( renderer.Materials[i] ) ) { Bounds = BBox.FromPoints( vertices.Select( v => v.Position ) ) };
				mesh.CreateVertexBuffer<Vertex>( vertices.Length, vertices );
				mesh.CreateIndexBuffer( indices.Length, indices );
				builder.AddMesh( mesh );
			}
		}
		return builder.Create();
	}
}

/// <summary>A candle's wax, wick or flame at one strength of its glow.</summary>
internal sealed class GlowLoader( ObjectRef asset, float level ) : ResourceLoader<GameMount>
{
	protected override object Load()
	{
		var material = StandardMaterial.Create( Host, Path, new( asset.Open(), asset.File.Fields ) );
		material.SetFeature( "F_SELF_ILLUM", level > 0 ? 1 : 0 );
		if ( level <= 0 ) return material;
		material.Set( "g_tSelfIllumMask", Texture.White );
		material.Set( "g_vSelfIllumTint", new Vector4( 1, 0.78f, 0.42f, 1 ) );
		material.Set( "g_flSelfIllumScale", 0.5f * level );
		return material;
	}
}

/// <summary>A candle or totem as the spawn menu makes it.</summary>
internal sealed class EntityPrefab( string kind, string title ) : ResourceLoader<GameMount>
{
	PrefabFile prefab;

	protected override object Load()
	{
		EntityData.Bounds( kind, out var preview );

		var builder = new PrefabBuilder().WithName( Path ).WithMetadata( "Title", title ).WithMetadata( "Group", Host.Title );
		if ( preview is not null ) builder.WithMetadata( "PreviewModel", preview );
		using ( builder.Scope() )
		{
			Game.ActiveScene.Enabled = false;
			var root = EntityData.Create( kind, title );
			root.Tags.Add( "removable" );
			// They fall, and the physics gun can move them. A totem is heavy enough to stay put when walked into.
			var body = root.AddComponent<Rigidbody>();
			if ( kind == EntityData.Totem ) body.MassOverride = 500;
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
