namespace Unity.OuterWilds;

/// <summary>
/// Something that can be sat in and flown: the controls, the thrust, the cameras, and being knocked about. What it looks
/// like and what breaks are up to each kind.
/// </summary>
public abstract class Craft : Component, Component.IDamageable, Component.ICollisionListener, ICameraModifier
{
	protected const float Meter = Space.Scale;
	const float Thrust = 26 * Meter, LiftThrust = 36 * Meter, TurnSpeed = 1.6f, IgnitionTime = 1;

	[Sync( SyncFlags.FromHost )] public GameObject Pilot { get; set; }
	/// <summary>Which way the thrusters are pushing, in the craft's space.</summary>
	[Sync( SyncFlags.FromHost )] public Vector3 Pushing { get; set; }

	/// <summary>The size of its model, in its own space.</summary>
	protected BBox Size { get; set; }

	/// <summary>Where the pilot's eyes are, in its own space.</summary>
	protected abstract Vector3 EyePoint { get; }
	protected virtual bool StartsOutside => false;
	protected virtual bool CanFly => true;
	protected virtual Vector3 Limit( Vector3 wish ) => wish;
	protected virtual string Readout() => "";

	/// <summary>A knock at a speed in meters a second, or a blow from a weapon. Only the host is told.</summary>
	protected virtual void Knocked( float speed, Vector3 where ) { }
	protected virtual void Struck( float damage, Vector3 where ) { }
	protected virtual void Flown( float amount ) { }
	/// <summary>Any other buttons of the pilot's.</summary>
	protected virtual void Pressed() { }

	// Host only.
	Vector3 move, turn, lastPosition, speedBefore;
	bool brake, needsIgnition, igniting;
	TimeSince sinceIgnition, sinceImpact = 10, sinceSteer;

	// Only for whoever is at this machine.
	protected PlayerController Seated { get; private set; }
	bool outside;
	Angles look, freeLook;

	/// <summary>The seat is one of the engine's chairs, so getting in and out works as it does anywhere.</summary>
	protected BaseChair Chair => GameObject.GetComponentInChildren<BaseChair>( true );

	/// <summary>Makes the seat of a craft's prefab, with a part that can be used and a place to get out to.</summary>
	internal static void AddChair( GameObject root, Vector3 seat, Vector3 eye, Vector3 exit )
	{
		var go = new GameObject( root, true, "Seat" ) { LocalPosition = seat };
		var box = go.AddComponent<BoxCollider>();
		box.Center = Vector3.Up * 20;
		box.Scale = new( 30, 30, 36 );
		var eyes = new GameObject( root, true, "Eyes" ) { LocalPosition = eye };
		var door = new GameObject( root, true, "Way out" ) { LocalPosition = exit };
		var chair = go.AddComponent<BaseChair>();
		chair.SeatPosition = go;
		chair.EyePosition = eyes;
		chair.ExitPoints = [door];
		// Weapons stay put away, or the physics gun takes hold of the craft from inside.
		chair.AllowWeapons = false;
		chair.PitchRange = new( -80, 80 );
		chair.YawRange = new( -170, 170 );
	}

	/// <summary>Follows who is in the chair, on every machine.</summary>
	void Occupancy()
	{
		var chair = Chair;
		var sitter = chair.IsValid() ? chair.GetOccupant() : null;
		if ( Networking.IsHost && Pilot != sitter?.GameObject )
		{
			Pilot = sitter?.GameObject;
			(needsIgnition, igniting, sinceSteer) = (Grounded(), false, 0);
			(move, turn, brake) = (default, default, false);
			if ( Pilot.IsValid() ) Boarded();
		}
		var mine = sitter is { IsValid: true, IsProxy: false } ? sitter : null;
		if ( mine == Seated ) return;
		Play( mine.IsValid() ? "buckle" : "unbuckle" );
		Seated = mine;
		(look, freeLook, outside) = (default, default, StartsOutside);
	}

	/// <summary>Turns whoever is in the chair out of it.</summary>
	protected void Unseat()
	{
		if ( Networking.IsHost && Chair is { } chair && chair.IsValid() && chair.GetOccupant() is { } sitter ) chair.Eject( sitter );
	}

	int ICameraModifier.CameraOrder => 310;

	protected Vector3 EyeWorld => WorldTransform.PointToWorld( EyePoint );
	protected Vector3 Middle => WorldTransform.PointToWorld( Size.Center );

	protected GameObject Child( GameObject parent, string name )
	{
		var go = new GameObject( parent, true, name );
		go.Flags |= GameObjectFlags.NotSaved | GameObjectFlags.NotNetworked;
		return go;
	}

	protected static PlayerController Local() => Game.ActiveScene.GetAllComponents<PlayerController>().FirstOrDefault( p => !p.IsProxy );

	/// <summary>How far the line of the player's sight passes from a point.</summary>
	protected static float Miss( PlayerController player, Vector3 point )
	{
		var from = player.EyePosition;
		var forward = player.EyeAngles.ToRotation().Forward;
		return (point - from - forward * Math.Max( Vector3.Dot( point - from, forward ), 0 )).Length;
	}

	/// <summary>Where on the craft someone is looking, if they are.</summary>
	protected Vector3? Aim( PlayerController player, float reach )
	{
		var from = player.EyePosition;
		var trace = Scene.Trace.Ray( from, from + player.EyeAngles.ToRotation().Forward * reach ).IgnoreGameObjectHierarchy( player.GameObject ).Run();
		return trace.Hit && trace.GameObject.IsValid() && trace.GameObject.Root == GameObject.Root ? trace.HitPosition : null;
	}

	protected SoundHandle Play( string cue, float volume = 1 )
	{
		if ( !ShipData.Sounds.TryGetValue( cue, out var path ) || SoundFile.Load( path ) is not { } file ) return null;
		var sound = Sound.PlayFile( file, volume );
		if ( !sound.IsValid() ) return null;
		sound.Parent = GameObject;
		sound.FollowParent = true;
		sound.Position = Middle;
		sound.Distance = 80 * Meter;
		sound.Falloff = new Curve( new( 0, 1 ), new( 0.15f, 0.9f ), new( 0.4f, 0.55f ), new( 0.7f, 0.25f ), new( 1, 0 ) );
		return sound;
	}

	protected void Loop( ref SoundHandle handle, string cue, bool wanted, float volume = 1 )
	{
		if ( !wanted )
		{
			handle?.Stop( 0.5f );
			handle = null;
		}
		else if ( !handle.IsValid() || handle.IsStopped ) handle = Play( cue, volume );
	}

	/// <summary>The controls, on the pilot's machine.</summary>
	protected void Controls()
	{
		Occupancy();
		if ( !Seated.IsValid() ) return;
		if ( Input.Down( "attack2" ) )
		{
			freeLook.pitch = Math.Clamp( freeLook.pitch + Input.AnalogLook.pitch, -70, 70 );
			freeLook.yaw = Math.Clamp( freeLook.yaw + Input.AnalogLook.yaw, -170, 170 );
		}
		else
		{
			freeLook = freeLook.LerpTo( default, Time.Delta * 8 );
			look += Input.AnalogLook;
		}
		// The mouse steers, so they go on facing forward.
		Seated.EyeAngles = default;
		if ( Input.Pressed( "view" ) ) outside = !outside;
		Pressed();
		DebugOverlay.ScreenText( new Vector2( Screen.Width / 2, Screen.Height - 80 ), Readout(), 16 );
	}

	protected override void OnFixedUpdate()
	{
		if ( Seated.IsValid() )
		{
			// Mouse movement since the last step, as a turning speed.
			var turning = new Vector3( 0, look.pitch, look.yaw ) * (MathF.PI / 180 / Time.Delta);
			if ( Input.Down( "run" ) ) turning = new( -turning.z, turning.y, 0 );
			var wish = Input.AnalogMove.WithZ( (Input.Down( "jump" ) ? 1 : 0) - (Input.Down( "duck" ) ? 1 : 0) );
			Steer( Seated.GameObject, wish, turning, Input.Down( "reload" ) );
			look = default;
		}
		if ( Networking.IsHost ) Fly();
	}

	protected bool Grounded()
	{
		var rigid = GetComponent<Rigidbody>();
		if ( !rigid.IsValid() || rigid.Velocity.Length > Meter ) return false;
		var from = Middle;
		var reach = Size.Size.z / 2 + Meter / 2;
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

		if ( Pilot.IsValid() && sinceSteer > 1 ) (move, turn, brake) = (default, default, false);
		if ( !Pilot.IsValid() || !CanFly )
		{
			Pushing = default;
			return;
		}

		var wish = Limit( move );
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
			Flown( wish.Length * Time.Delta );
		}
		if ( landed ) return;
		// Comes to a stop and holds itself up.
		if ( brake ) rigid.ApplyForce( (-rigid.Velocity * 2 - Scene.PhysicsWorld.Gravity) * rigid.Mass );
		var spin = new Vector3( Math.Clamp( turn.x, -TurnSpeed, TurnSpeed ), Math.Clamp( turn.y, -TurnSpeed, TurnSpeed ), Math.Clamp( turn.z, -TurnSpeed, TurnSpeed ) );
		rigid.AngularVelocity = rigid.AngularVelocity.LerpTo( WorldRotation * spin, Time.Delta * 6 );
	}

	protected virtual void Boarded() { }

	[Rpc.Host]
	void Steer( GameObject who, Vector3 wish, Vector3 turning, bool braking )
	{
		if ( who != Pilot ) return;
		(move, turn, brake, sinceSteer) = (wish, turning, braking, 0);
	}

	[Rpc.Broadcast( NetFlags.HostOnly )]
	void Ignite() => Play( "ignition" );

	void ICameraModifier.ModifyCamera( CameraComponent camera, ref CameraView view )
	{
		if ( Scene.Camera != camera || !Seated.IsValid() ) return;
		if ( !outside )
		{
			view.Position = EyeWorld;
			view.Rotation = WorldRotation * freeLook.ToRotation();
			return;
		}

		// Far enough back to see all of it, pulled in if something is in the way.
		var rotation = WorldRotation * freeLook.ToRotation();
		float back = Math.Max( Size.Size.Length * 1.1f, 6 * Meter );
		var wanted = Middle - rotation.Forward * back + rotation.Up * back * 0.25f;
		var trace = Scene.Trace.Ray( Middle, wanted ).IgnoreGameObjectHierarchy( GameObject ).IgnoreGameObjectHierarchy( Seated.GameObject ).Radius( 8 ).Run();
		view.Position = trace.Hit ? trace.EndPosition : wanted;
		view.Rotation = Rotation.LookAt( Middle + rotation.Forward * back * 0.5f - view.Position, rotation.Up );
	}

	void ICollisionListener.OnCollisionStart( Collision collision )
	{
		if ( !Networking.IsHost || sinceImpact < 0.4f ) return;
		var other = collision.Other.GameObject;
		if ( other.IsValid() && other.Root.GetComponent<PlayerController>().IsValid() ) return;
		// The engine's figure can be nothing for something that is being swung about, so the craft's own is used too.
		float speed = Math.Max( Math.Abs( collision.Contact.NormalSpeed ), Math.Abs( Vector3.Dot( speedBefore, collision.Contact.Normal ) ) ) / Meter;
		if ( speed < 4 ) return;
		sinceImpact = 0;
		Knocked( speed, collision.Contact.Point );
	}

	void IDamageable.OnDamage( in DamageInfo info )
	{
		if ( Networking.IsHost && info.Damage > 0 ) Struck( info.Damage, info.Position );
	}

	protected override void OnDisabled() => Unseat();
}
