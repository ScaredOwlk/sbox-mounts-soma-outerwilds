using Sandbox.Npcs;
using Sandbox.Npcs.Schedules;
using Sandbox.Npcs.Tasks;

namespace Unity.OuterWilds;

/// <summary>How much a ghostbird knows about who it hunts. The same four steps as the original's threat awareness.</summary>
internal enum Awareness
{
	Normal = 0,
	Amiss = 10,
	SomeoneHere = 20,
	Confirmed = 30
}

/// <summary>The things it says. The first few don't cut off what it is already saying.</summary>
internal enum Voice
{
	Chase,
	Stalk,
	Peek,
	Search,
	Grab,
	Snap,
	Shout,
	Death,
	Investigate,
	Fail
}

/// <summary>
/// One of the Stranger's ghostbirds. It patrols until it sees someone, shines its lantern on them while it makes up its
/// mind, screams, runs them down and grabs. Anything it can see and hurt is prey, players and other NPCs alike,
/// except for other ghostbirds.
/// </summary>
[Hide]
public sealed class GhostbirdNpc : BaseNpc, Component.IDamageable.IEvents
{
	// The original's numbers are in metres.
	const float Meter = Space.Scale;

	internal const float PatrolSpeed = 2 * Meter, ChaseSpeed = 8 * Meter;
	internal const float SightRange = 50 * Meter;
	// The original's reach, and two feet more.
	internal const float GrabDistance = 2 * Meter + 24, GrabBelow = 2 * Meter, GrabAbove = 3 * Meter, GrabAngle = 20;

	/// <summary>How long the hand is raised before it closes.</summary>
	internal const float GrabWindow = 0.5f;

	/// <summary>How long it can't see someone before it gives up following them and heads for where they were.</summary>
	const float LoseSight = 0.6f;

	/// <summary>How far away another ghostbird can be and still count as around to scream to.</summary>
	const float ScreamRange = 40 * Meter;

	/// <summary>The fastest it turns, in degrees a second.</summary>
	const float TurnRate = 180;

	/// <summary>How long it stays on alert after it last saw or heard of anyone.</summary>
	const float Memory = 60;

	// What it is busy with, which decides what it plays.
	internal const string Lantern = "lantern", Scream = "scream", Grab = "grab", Lift = "lift", Chase = "chase", Dead = "dead";

	/// <summary>How far below the hold point their feet go. The original holds the middle of the body there.</summary>
	[Property] public float HoldDrop { get; set; } = Meter;

	/// <summary>How much a swing hurts. A target that it would kill is taken hold of instead, and finished off.</summary>
	[Property] public float GrabDamage { get; set; } = 100;

	/// <summary>The seconds between one grab and the next.</summary>
	[Property] public float GrabCooldown { get; set; } = 2;

	[Sync( SyncFlags.FromHost )] internal string Act { get; set; }
	[Sync( SyncFlags.FromHost )] internal bool Hostile { get; set; }
	[Sync( SyncFlags.FromHost )] internal bool BlowsOut { get; set; }

	/// <summary>The one the others hunt along with the players. It harms nobody.</summary>
	[Property] public bool Prisoner { get; set; }

	public override string Faction => "ghostbird";

	internal Awareness Awareness { get; private set; }
	internal float SinceSeen => sinceSeen;

	/// <summary>Who is in its hand, if anyone.</summary>
	internal GameObject Carried { get; private set; }

	/// <summary>Who it has claimed with a killing grab, so that no other ghostbird goes for them.</summary>
	internal GameObject Victim { get; private set; }

	ArtifactRig artifact;
	string artifactBone;
	bool attached;
	TimeSince sinceContact, sinceLit = float.MaxValue;
	TimeUntil nextProvoke;

	GameObject quarry;

	/// <summary>Everyone it has found out about who is still alive. It stays on alert while there is anyone.</summary>
	readonly List<GameObject> known = [];

	/// <summary>Whether it has yet to go and look at the last place.</summary>
	bool fresh;

	static GhostbirdNpc screamer;
	SoundHandle voice;
	TimeSince sinceChaseCall = 100, sinceStalkCall = 100;
	int gait;
	string handBone, soundClip;
	float soundTime;

	// What was changed on whoever is held, to put back after.
	PlayerController heldPlayer;
	Rigidbody heldBody;
	NavMeshAgent heldAgent;
	bool hadInput, hadLook, hadMotion, hadAgent, hadColliders;
	Vector3 heldFrom;
	TimeSince heldSince;
	Vector3? lastKnown;
	TimeSince sinceSeen = float.MaxValue, sinceGrab = float.MaxValue, clipSince = float.MaxValue;
	TimeUntil removal;
	bool removing;
	float lastYaw, turnRate;
	string idleUnaware, idleHostile, idleLantern, walk, stalk, stalkLeft, stalkRight, run, runLeft, runRight, turnLeft, turnRight;
	string scream, grab, snap, blowOut, death;

	/// <summary>
	/// Makes every other NPC an enemy of this one from the start, as most only fight back, and not all of those. Those that
	/// come along later are caught the next time round.
	/// </summary>
	void Provoke()
	{
		nextProvoke = 0.5f;
		if ( Prisoner || Act == Dead ) return;
		foreach ( var other in Scene.GetAllComponents<BaseNpc>() )
			if ( other is not GhostbirdNpc ) other.SetRelationship( GameObject, Disposition.Hostile );
	}

	/// <summary>Every player and NPC is an enemy, whichever game it came from. Only its own kind are not.</summary>
	public override Relationship GetRelationship( GameObject other )
	{
		if ( Prisoner || !other.IsValid() || other.Root == GameObject.Root ) return new( Disposition.Friendly );
		if ( other.Root.GetComponent<GhostbirdNpc>() is { IsValid: true } bird )
			return new( bird.Prisoner ? Disposition.Hostile : Disposition.Friendly );
		if ( other.Root.GetComponent<BaseNpc>().IsValid() || other.Root.GetComponent<PlayerController>().IsValid()
			|| other.Root.Tags.Has( "npc" ) || other.Root.Tags.Has( "player" ) )
			return new( Disposition.Hostile );
		return base.GetRelationship( other );
	}

	protected override void OnStart()
	{
		base.OnStart();
		// So that changing from one clip to the next is a blend, not a jump.
		Renderer.Sequence.Blending = true;
		// The default takes seconds to get up to a run.
		if ( GetComponent<NavMeshAgent>() is { } agent ) agent.Acceleration = 2000;
		artifactBone = Renderer.Model.Bones.AllBones.Select( b => b.Name ).FirstOrDefault( b => b.EndsWith( "HandAttachR", StringComparison.OrdinalIgnoreCase ) );
		if ( artifactBone is not null && ArtifactData.Nodes.Count > 0 )
		{
			var held = new GameObject( GameObject, true, "Artifact" );
			held.Flags |= GameObjectFlags.NotSaved | GameObjectFlags.NotNetworked;
			artifact = held.AddComponent<ArtifactRig>();
		}
		var model = Renderer.Model;
		var names = model.AnimationNames.ToArray();
		string Find( string wanted, params string[] words ) =>
			names.FirstOrDefault( n => n.Equals( wanted, StringComparison.OrdinalIgnoreCase ) )
			?? names.FirstOrDefault( n => n.Contains( wanted, StringComparison.OrdinalIgnoreCase ) )
			?? Pick( model, words );

		idleUnaware = Find( "Ghostbird_Idle_Unaware", "idle", "stand" ) ?? names.FirstOrDefault();
		idleHostile = Find( "Ghostbird_Idle_Grab_v2" ) ?? idleUnaware;
		idleLantern = Find( "Ghostbird_Idle_LanternUp" ) ?? idleHostile;
		walk = Find( "Ghostbird_WalkForwardUnaware", "walk" ) ?? idleUnaware;
		if ( Prisoner )
		{
			idleUnaware = Find( "Prisoner_Idle", "idle" ) ?? idleUnaware;
			walk = Find( "Prisoner_Walk_Forward", "walk" ) ?? idleUnaware;
		}
		stalk = Find( "Ghostbird_Walk_Forward_Stalking", "stalk" ) ?? walk;
		stalkLeft = Find( "Ghostbird_Walk_Left_Stalking" ) ?? stalk;
		stalkRight = Find( "Ghostbird_Walk_Right_Stalking" ) ?? stalk;
		run = Find( "Ghostbird_Run_Forward_Chase", "run", "chase" ) ?? stalk;
		runLeft = Find( "Ghostbird_Run_Left_Chase" ) ?? run;
		runRight = Find( "Ghostbird_Run_Right_Chase" ) ?? run;
		turnLeft = Find( "Ghostbird_TurnLeft" );
		turnRight = Find( "Ghostbird_TurnRight" );
		scream = Find( "Ghostbird_SeePlayer_Scream_v2", "scream" ) ?? idleHostile;
		grab = Find( "Ghostbird_Grab_v2", "grab" ) ?? idleHostile;
		snap = Find( "Ghostbird_LiftPlayer_SnapNeck", "snap" ) ?? grab;
		blowOut = Find( "Ghostbird_LiftPlayer_BlowOut" ) ?? snap;
		death = Find( "Ghostbird_Death_v2", "death" );
	}

	/// <summary>The first clip that has one of the words in its name, tried in order.</summary>
	internal static string Pick( Model model, params string[] words )
	{
		foreach ( var word in words )
			if ( model.AnimationNames.FirstOrDefault( name => name.Contains( word, StringComparison.OrdinalIgnoreCase ) ) is { } clip ) return clip;
		return null;
	}

	/// <summary>The degrees from one heading to another, left or right.</summary>
	static float Wrap( float degrees ) => (degrees + 540) % 360 - 180;

	protected override void OnUpdate()
	{
		base.OnUpdate();
		if ( !IsValid ) return;
		float yaw = WorldRotation.Yaw();
		float rate = Time.Delta > 0 ? Wrap( yaw - lastYaw ) / Time.Delta : 0;
		lastYaw = yaw;
		turnRate += (rate - turnRate) * Math.Min( Time.Delta * 8, 1 );
		if ( !Tags.Has( "ragdoll" ) ) Animate();
		PlayAnimationSounds();
		if ( Networking.IsHost && nextProvoke ) Provoke();
		if ( artifact.IsValid() )
		{
			// Open while it is calm, focused while it makes up its mind, and shut once it is after someone.
			artifact.Concealed = Hostile || Act is Scream or Grab or Lift or Dead;
			artifact.Focused = Act == Lantern;
		}
		if ( Speaking ) voice.Position = Mouth;
		if ( Act == Dead ) Remove();
	}

	internal string ScreamClip => scream;
	internal string GrabClip => grab;
	internal string LiftClip => BlowsOut && blowOut is not null ? blowOut : snap;

	/// <summary>When an event of a clip happens, or else a stand-in.</summary>
	internal static float Cue( string clip, string function, float otherwise )
	{
		if ( clip is not null && GhostbirdEvents.Clips.TryGetValue( clip, out var events ) )
			foreach ( var e in events )
				if ( e.Function == function ) return e.Time;
		return otherwise;
	}

	void Play( string clip, bool looping, bool immediately )
	{
		if ( clip is null ) return;
		var sequence = Renderer.Sequence;
		if ( sequence.Name == clip || !immediately && clipSince < 0.3f ) return;
		sequence.Looping = looping;
		sequence.Name = clip;
		clipSince = 0;
	}

	void Animate()
	{
		if ( !Renderer.IsValid() || idleUnaware is null ) return;
		if ( Prisoner && Act != Dead && Act != Lift )
		{
			Play( Animation.MoveVelocity.WithZ( 0 ).Length > 5 ? walk : idleUnaware, true, false );
			return;
		}
		switch ( Act )
		{
			case Dead: Play( death ?? idleUnaware, false, true ); return;
			case Lift: Play( LiftClip, false, true ); return;
			case Grab: Play( grab, false, true ); return;
			case Scream: Play( scream, false, true ); return;
		}

		var velocity = Animation.MoveVelocity.WithZ( 0 );
		float speed = velocity.Length;
		// Which way it is going compared to which way it faces.
		float side = speed > 1 ? Wrap( Rotation.LookAt( velocity.Normal ).Yaw() - WorldRotation.Yaw() ) : 0;
		bool left = side > 50 && side < 130, right = side < -50 && side > -130;
		bool running = speed > ChaseSpeed * 0.6f || Act == Chase && speed > 5;
		CallGait( running ? 2 : speed > 5 && Hostile ? 1 : 0 );
		if ( running )
		{
			Play( left ? runLeft : right ? runRight : run, true, false );
		}
		else if ( speed > 5 )
		{
			Play( !Hostile ? walk : left ? stalkLeft : right ? stalkRight : stalk, true, false );
		}
		else if ( Act == Lantern )
		{
			Play( idleLantern, true, true );
		}
		else if ( Math.Abs( turnRate ) > 45 && turnLeft is not null && turnRight is not null )
		{
			Play( turnRate > 0 ? turnLeft : turnRight, true, false );
		}
		else
		{
			Play( Hostile ? idleHostile : idleUnaware, true, false );
		}
	}

	void CallGait( int now )
	{
		if ( now == gait || !Networking.IsHost ) return;
		gait = now;
		if ( now == 2 && sinceChaseCall > 6 )
		{
			sinceChaseCall = 0;
			Say( Voice.Chase );
		}
		if ( now == 1 && sinceStalkCall > 6 )
		{
			sinceStalkCall = 0;
			Say( Voice.Stalk );
		}
	}

	internal bool Speaking => voice.IsValid() && !voice.IsStopped;

	Vector3 Mouth => WorldPosition + Vector3.Up * EyeHeight;

	/// <summary>Everyone hears it.</summary>
	internal void Say( Voice what ) => Voiced( (int)what );

	// The number goes over the network, as the engine can't send an enum of our own.
	[Rpc.Broadcast( NetFlags.HostOnly )]
	void Voiced( int number )
	{
		var what = (Voice)number;
		if ( Speaking && what <= Voice.Search ) return;
		if ( !GhostbirdVoices.Paths.TryGetValue( what, out var paths ) ) return;
		if ( SoundFile.Load( paths[Game.Random.Next( paths.Length )] ) is not { } file ) return;
		voice?.Stop( 0.1f );
		voice = Sound.PlayFile( file );
		if ( voice.IsValid() ) voice.Position = Mouth;
	}

	/// <summary>Whether a clip has played to its end. It is also over if it never gets going.</summary>
	internal bool ClipFinished( string clip )
	{
		var sequence = Renderer.Sequence;
		return sequence.Name == clip && sequence.Duration > 0 && sequence.Time >= sequence.Duration - 0.05f;
	}

	/// <summary>The nearest thing it can see and hurt.</summary>
	internal GameObject FindPrey()
	{
		if ( Senses.IsValid() )
		{
			var prey = new[] { Senses.FindNearestVisible( "player" ), Senses.FindNearestVisible( "npc" ) }
				.Concat( Senses.VisibleHostiles )
				.Where( IsPrey )
				.Where( who => !Claimed( who ) )
				.OrderBy( who => who.WorldPosition.Distance( WorldPosition ) )
				.FirstOrDefault();
			if ( prey.IsValid() ) return prey;
		}
		// Right up close it can slip out of view for a moment.
		return sinceSeen < LoseSight && IsPrey( quarry ) && !Claimed( quarry ) && IsClose( quarry ) ? quarry : null;
	}

	bool IsPrey( GameObject who ) => who.IsValid() && who.Root != GameObject.Root && IsLiveTarget( who ) && !who.Root.Tags.Has( "dead" )
		&& who.Root.GetComponent<GhostbirdNpc>() is not { IsValid: true, Prisoner: false };

	internal bool Claimed( GameObject who ) => who.IsValid()
		&& Scene.GetAllComponents<GhostbirdNpc>().Any( g => g != this && g.Victim.IsValid() && g.Victim == who.Root );

	internal bool CoolingDown => sinceGrab <= GrabCooldown;

	internal bool ReadyToGrab( GameObject who ) => !CoolingDown && !Claimed( who ) && FlatDistance( who ) < GrabDistance
		&& Math.Abs( who.WorldPosition.z - WorldPosition.z ) < GrabAbove;

	internal bool IsClose( GameObject who ) => FlatDistance( who ) < GrabDistance * 2;

	/// <summary>Drops the dead from its mind, and calms down once there is nobody left.</summary>
	internal void Forget()
	{
		known.RemoveAll( who => !IsPrey( who ) );
		if ( Awareness >= Awareness.Confirmed && (known.Count == 0 || sinceContact > Memory) ) Settle();
	}

	/// <summary>It is on its way to the last place.</summary>
	internal void Looking() => fresh = false;

	protected override BaseSchedule SelectSchedule()
	{
		if ( Act == Dead ) return GetSchedule<DeadSchedule>();
		if ( Prisoner ) return GetSchedule<WanderSchedule>();
		Forget();
		var prey = FindPrey();
		if ( prey.IsValid() )
		{
			Sight( prey );
			if ( Awareness < Awareness.Confirmed )
			{
				Raise( Awareness.SomeoneHere );
				var identify = GetSchedule<IdentifySchedule>();
				identify.Target = prey;
				return identify;
			}
			quarry = prey;
			if ( ReadyToGrab( prey ) )
			{
				var seize = GetSchedule<GrabSchedule>();
				seize.Target = prey;
				return seize;
			}
			var chase = GetSchedule<ChaseSchedule>();
			chase.Target = prey;
			return chase;
		}

		bool alert = Awareness >= Awareness.Confirmed;
		if ( !alert && !fresh && Senses.IsValid() && Senses.Disturbance is { } noise )
		{
			Raise( Awareness.Amiss );
			(lastKnown, fresh) = (noise.Position, true);
		}
		if ( lastKnown is { } place )
		{
			// Run to where they were, and a little past. After that, comb the area in long legs.
			if ( fresh || alert )
			{
				var search = GetSchedule<SearchSchedule>();
				var past = alert ? (place - WorldPosition).WithZ( 0 ).Normal * 3 * Meter : default;
				search.Place = fresh ? place + past : PatrolPoint( place );
				search.Speed = fresh && alert ? ChaseSpeed : PatrolSpeed;
				search.Look = fresh ? 6 : 2.5f;
				search.TurnFirst = fresh && !alert;
				return search;
			}
			// It looked, and there was nothing.
			Say( Voice.Fail );
			Settle();
		}
		return GetSchedule<WanderSchedule>();
	}

	Vector3 PatrolPoint( Vector3 home )
	{
		var ahead = Rotation.FromYaw( WorldRotation.Yaw() + Game.Random.Float( -60, 60 ) ).Forward;
		var point = WorldPosition + ahead * Game.Random.Float( 10, 18 ) * Meter;
		// Not so far that it forgets what it came for.
		return point.Distance( home ) < 30 * Meter ? point : home + Vector3.Random.WithZ( 0 ) * 5 * Meter;
	}

	internal Vector3 Head => Mouth;

	/// <summary>Someone's focused light is on it.</summary>
	internal void Lit( Vector3 from )
	{
		if ( Prisoner || Act == Dead || Awareness >= Awareness.Confirmed || ActiveSchedule is IdentifySchedule || sinceLit < 4 ) return;
		sinceLit = 0;
		(lastKnown, fresh) = (from, true);
		Raise( Awareness.Amiss );
		Say( Voice.Investigate );
		EndCurrentSchedule();
	}

	void IDamageable.IEvents.OnDying( IDamageable.DyingEvent death )
	{
		if ( death.Victim != GameObject ) return;
		// It plays its death before it goes.
		death.Cancelled = true;
		Health = 1;
		if ( Act == Dead ) return;
		(Act, Hostile) = (Dead, false);
		Say( Voice.Death );
		Drop();
		Victim = null;
		Tags.Remove( "npc" );
		Tags.Add( "dead" );
		removing = false;
		EndCurrentSchedule();
	}

	/// <summary>Takes it away once the death has played.</summary>
	void Remove()
	{
		if ( !Networking.IsHost ) return;
		if ( !removing && ClipFinished( death ?? idleUnaware ) ) (removing, removal) = (true, 3);
		if ( removing && removal ) GameObject.Destroy();
	}

	protected override void OnDamaged( IDamageable.DamageEvent damage )
	{
		base.OnDamaged( damage );
		var who = damage.Instigator;
		if ( Act == Dead || !who.IsValid() || who.Root.GetComponent<GhostbirdNpc>().IsValid() ) return;
		// Whoever hurt it is no longer a stranger.
		Alert( who.Root );
	}

	/// <summary>It learns who is here and where, without having seen them.</summary>
	internal void Alert( GameObject who )
	{
		if ( Prisoner || Act == Dead || Carried.IsValid() || !IsPrey( who ) ) return;
		if ( !known.Contains( who ) ) known.Add( who );
		(lastKnown, fresh) = (who.WorldPosition, true);
		sinceContact = 0;
		Raise( Awareness.Confirmed );
		if ( ActiveSchedule is not (ChaseSchedule or GrabSchedule) ) EndCurrentSchedule();
	}

	IEnumerable<GhostbirdNpc> Others() => Scene.GetAllComponents<GhostbirdNpc>()
		.Where( g => g != this && !g.Prisoner && g.Act != Dead && g.WorldPosition.Distance( WorldPosition ) < ScreamRange );

	/// <summary>Screams, if there is anyone to hear it and nobody else is already screaming.</summary>
	internal bool StartScream()
	{
		if ( screamer.IsValid() && screamer != this && screamer.Act == Scream || !Others().Any() ) return false;
		screamer = this;
		Act = Scream;
		Say( Voice.Shout );
		return true;
	}

	/// <summary>What the scream tells the others.</summary>
	internal void Tell( GameObject who )
	{
		foreach ( var other in Others().ToArray() ) other.Alert( who );
	}

	void Raise( Awareness level )
	{
		if ( level <= Awareness ) return;
		Awareness = level;
		Hostile = Awareness >= Awareness.Confirmed;
	}

	void Settle()
	{
		Awareness = Awareness.Normal;
		Hostile = false;
		(lastKnown, fresh) = (null, false);
		known.Clear();
	}

	internal bool Sees( GameObject who ) => Senses.IsValid() && who.IsValid()
		&& new[] { Senses.FindNearestVisible( "player" ), Senses.FindNearestVisible( "npc" ) }.Concat( Senses.VisibleHostiles )
			.Any( seen => seen.IsValid() && seen.Root == who.Root );

	internal void Sight( GameObject who )
	{
		if ( !known.Contains( who ) ) known.Add( who );
		(lastKnown, sinceSeen, fresh) = (who.WorldPosition, 0, true);
		sinceContact = 0;
	}

	internal void Confirm( GameObject who )
	{
		Sight( who );
		Raise( Awareness.Confirmed );
	}

	float FlatDistance( GameObject who ) => (who.WorldPosition - WorldPosition).WithZ( 0 ).Length;

	/// <summary>The degrees it would turn, left or right, to face someone.</summary>
	float TurnTo( GameObject who )
	{
		var to = (who.WorldPosition - WorldPosition).WithZ( 0 );
		if ( to.IsNearZeroLength ) return 0;
		return Wrap( Rotation.LookAt( to.Normal ).Yaw() - WorldRotation.Yaw() );
	}

	internal void Face( GameObject who ) => Turn( TurnTo( who ) );

	internal void FaceYaw( float yaw ) => Turn( Wrap( yaw - WorldRotation.Yaw() ) );

	void Turn( float degrees )
	{
		float step = Math.Clamp( degrees, -TurnRate * Time.Delta, TurnRate * Time.Delta );
		GameObject.WorldRotation = Rotation.FromYaw( WorldRotation.Yaw() + step );
	}

	/// <summary>Whether someone is where the hand can close on them: close, not far above or below, and in front.</summary>
	internal bool CanGrab( GameObject who )
	{
		float height = who.WorldPosition.z - WorldPosition.z;
		return FlatDistance( who ) < GrabDistance * 1.15f && height > -GrabBelow && height < GrabAbove && Math.Abs( TurnTo( who ) ) < GrabAngle * 1.75f;
	}

	static IDamageable DamageableOf( GameObject who ) => who.Root.Components.GetAll<IDamageable>().FirstOrDefault( d => d.MaxHealth > 0 );

	/// <summary>Closes the hand. Returns whether it caught anyone, and whether that would kill them.</summary>
	internal bool Seize( GameObject who, out bool kills )
	{
		sinceGrab = 0;
		kills = false;
		if ( Claimed( who ) || !CanGrab( who ) || DamageableOf( who ) is not { } victim ) return false;
		kills = victim.Health <= GrabDamage;
		if ( !kills )
		{
			victim.OnDamage( new DamageInfo { Damage = GrabDamage, Attacker = GameObject, Position = who.WorldPosition + Vector3.Up * 40 } );
			return true;
		}
		Victim = who.Root;
		BlowsOut = who.Root.GetComponentInChildren<ArtifactWeapon>().IsValid();
		return true;
	}

	/// <summary>Picks up the one it has hold of.</summary>
	[Rpc.Broadcast( NetFlags.HostOnly )]
	internal void PickUp()
	{
		if ( !Carried.IsValid() ) return;
		attached = true;
		(heldFrom, heldSince) = (Carried.WorldPosition, 0);
	}

	/// <summary>Stops someone where they stand, on every machine, until they are picked up.</summary>
	[Rpc.Broadcast( NetFlags.HostOnly )]
	internal void TakeHold( GameObject who )
	{
		Unhold();
		if ( !who.IsValid() ) return;
		// A totem pulling them lets go first, so that what is put back after is their own.
		foreach ( var totem in Scene.GetAllComponents<GrappleTotem>().ToArray() ) totem.Release( who.Root );
		Carried = who.Root;
		(heldFrom, heldSince) = (Carried.WorldPosition, 0);

		var bones = Renderer.Model.Bones.AllBones.Select( b => b.Name ).ToArray();
		handBone = bones.FirstOrDefault( b => b.EndsWith( "LiftHoldTarget", StringComparison.OrdinalIgnoreCase ) )
			?? bones.FirstOrDefault( b => b.EndsWith( "HandAttachL", StringComparison.OrdinalIgnoreCase ) );
		if ( handBone is null ) Log.Warning( "The ghostbird has no LiftHoldTarget or HandAttachL bone." );

		// Only whoever owns the object can move it.
		if ( Carried.IsProxy ) return;
		heldPlayer = Carried.GetComponent<PlayerController>();
		heldBody = Carried.GetComponent<Rigidbody>();
		heldAgent = Carried.GetComponent<NavMeshAgent>();
		if ( heldPlayer.IsValid() )
		{
			(hadInput, hadLook) = (heldPlayer.UseInputControls, heldPlayer.UseLookControls);
			heldPlayer.UseInputControls = heldPlayer.UseLookControls = false;
			// Their capsule would shove the bird around.
			if ( heldPlayer.ColliderObject.IsValid() )
			{
				hadColliders = heldPlayer.ColliderObject.Enabled;
				heldPlayer.ColliderObject.Enabled = false;
			}
		}
		if ( heldBody.IsValid() )
		{
			hadMotion = heldBody.MotionEnabled;
			heldBody.Velocity = default;
			heldBody.MotionEnabled = false;
		}
		if ( heldAgent.IsValid() )
		{
			hadAgent = heldAgent.Enabled;
			heldAgent.Enabled = false;
		}
	}

	/// <summary>Gives up its claim, and lets go.</summary>
	internal void Release()
	{
		Drop();
		Victim = null;
	}

	/// <summary>Lets go without ending them.</summary>
	internal void Drop()
	{
		if ( Carried is not null ) LetGo();
	}

	[Rpc.Broadcast( NetFlags.HostOnly )]
	void LetGo() => Unhold();

	void Unhold()
	{
		if ( heldPlayer.IsValid() )
		{
			(heldPlayer.UseInputControls, heldPlayer.UseLookControls) = (hadInput, hadLook);
			if ( heldPlayer.ColliderObject.IsValid() ) heldPlayer.ColliderObject.Enabled = hadColliders;
		}
		if ( heldBody.IsValid() ) heldBody.MotionEnabled = hadMotion;
		if ( heldAgent.IsValid() ) heldAgent.Enabled = hadAgent;
		(heldPlayer, heldBody, heldAgent, Carried) = (null, null, null, null);
		attached = false;
	}

	protected override void OnDisabled()
	{
		Unhold();
		base.OnDisabled();
	}

	/// <summary>Keeps what it holds in its hands, after the animation has moved them.</summary>
	protected override void OnPreRender()
	{
		if ( artifact.IsValid() && Renderer.TryGetBoneTransform( artifactBone, out var right ) )
			artifact.Hang( right.Position, Rotation.FromYaw( WorldRotation.Yaw() ) * ArtifactData.Orientation );

		if ( !Carried.IsValid() || Carried.IsProxy ) return;
		var place = handBone is not null && Renderer.TryGetBoneTransform( handBone, out var bone )
			? bone.Position
			: WorldPosition + WorldRotation.Forward * 30 + Vector3.Up * 90;
		// They stay put until the lift, then are pulled up into the hand.
		Carried.WorldPosition = attached ? Vector3.Lerp( heldFrom, place - Vector3.Up * HoldDrop, Math.Min( heldSince / 0.25f, 1 ) ) : heldFrom;
		if ( heldPlayer.IsValid() )
		{
			var face = WorldPosition + Vector3.Up * EyeHeight;
			heldPlayer.EyeAngles = Rotation.LookAt( (face - heldPlayer.EyePosition).Normal ).Angles();
		}
	}

	/// <summary>Plays what the current clip's events ask for, as it passes them.</summary>
	void PlayAnimationSounds()
	{
		if ( !Renderer.IsValid() ) return;
		var sequence = Renderer.Sequence;
		var clip = sequence.Name;
		float now = sequence.Time, last = soundTime;
		if ( clip != soundClip ) (soundClip, last) = (clip, -1);
		soundTime = now;
		if ( clip is null || !GhostbirdEvents.Clips.TryGetValue( clip, out var events ) ) return;
		foreach ( var e in events )
		{
			bool passed = now >= last ? e.Time > last && e.Time <= now : e.Time > last || e.Time <= now;
			if ( passed && e.Sound is not null && SoundFile.Load( e.Sound ) is { } file && Sound.PlayFile( file ) is { } sound ) sound.Position = Mouth;
		}
	}

	/// <summary>Ends whoever it lifted.</summary>
	internal void Finish()
	{
		var who = Carried;
		Drop();
		known.Remove( who );
		if ( who.IsValid() && DamageableOf( who ) is { } victim )
			victim.OnDamage( new DamageInfo { Damage = victim.Health + victim.MaxHealth, Attacker = GameObject, Position = who.WorldPosition } );
	}
}

/// <summary>Turns to look at someone with its lantern up, makes up its mind, and screams. It stays where it is.</summary>
internal sealed class IdentifySchedule : BaseSchedule
{
	public GameObject Target { get; set; }
	public override int Priority => SchedulePriorities.Combat;

	protected override void OnStart()
	{
		float meters = Npc.WorldPosition.Distance( Target.WorldPosition ) / Space.Scale;
		float delay = 0.1f + 1.4f * Math.Clamp( (meters - 5) / 20, 0, 1 );
		AddTask( new FaceTask( Target, delay ) );
		AddTask( new ConfirmTask( Target ) );
		AddTask( new ScreamTask( Target ) );
	}

	protected override void OnEnd()
	{
		((GhostbirdNpc)Npc).Act = null;
		Npc.Animation.ClearLookTarget();
	}

	protected override bool ShouldCancel() => !BaseNpc.IsLiveTarget( Target );
}

/// <summary>Runs at someone until it's close enough to grab, or loses them.</summary>
internal sealed class ChaseSchedule : BaseSchedule
{
	public GameObject Target { get; set; }
	public override int Priority => SchedulePriorities.Combat;
	public override bool Interruptible => false;

	protected override void OnStart()
	{
		((GhostbirdNpc)Npc).Act = GhostbirdNpc.Chase;
		AddTask( new RunDownTask( Target ) );
	}

	protected override void OnEnd()
	{
		var npc = (GhostbirdNpc)Npc;
		if ( npc.Act == GhostbirdNpc.Chase ) npc.Act = null;
	}

	protected override bool ShouldCancel()
	{
		var npc = (GhostbirdNpc)Npc;
		if ( !BaseNpc.IsLiveTarget( Target ) || npc.Claimed( Target ) ) return true;
		if ( npc.Sees( Target ) || npc.IsClose( Target ) ) npc.Sight( Target );
		// Stop running only to grab.
		if ( npc.ReadyToGrab( Target ) ) return true;
		return npc.SinceSeen > 0.6f;
	}
}

/// <summary>Runs flat out at someone.</summary>
sealed class RunDownTask( GameObject target ) : BaseTask
{
	TimeUntil next;

	protected override void OnStart() => next = 0;

	protected override TaskResult OnUpdate()
	{
		if ( !target.IsValid() || Npc.Movement is not { } movement ) return TaskResult.Failed;
		var npc = (GhostbirdNpc)Npc;
		var to = (target.WorldPosition - npc.WorldPosition).WithZ( 0 );
		// It waits for its hand rather than walking through them.
		if ( npc.CoolingDown && to.Length < GhostbirdNpc.GrabDistance * 0.8f )
		{
			movement.Stop();
			npc.Face( target );
			return TaskResult.Running;
		}
		if ( !next ) return TaskResult.Running;
		next = 0.2f;
		// Aiming past them up close keeps it from braking as it arrives.
		var point = to.Length < 6 * Space.Scale ? target.WorldPosition + to.Normal * 3 * Space.Scale : target.WorldPosition;
		movement.MoveTo( point, 0, GhostbirdNpc.ChaseSpeed, null );
		return TaskResult.Running;
	}

	protected override void OnEnd() => Npc.Movement?.Stop();
}

/// <summary>Raises a hand and closes it. If that lifts them, they go in the hand until the end.</summary>
internal sealed class GrabSchedule : BaseSchedule
{
	public GameObject Target { get; set; }
	public override int Priority => SchedulePriorities.Combat;
	public override bool Interruptible => false;

	protected override void OnStart()
	{
		AddTask( new StrikeTask( Target ) );
		AddTask( new LiftTask() );
	}

	protected override void OnEnd()
	{
		var npc = (GhostbirdNpc)Npc;
		npc.Act = null;
		npc.Release();
		npc.Animation.ClearLookTarget();
	}

	protected override bool ShouldCancel()
	{
		var npc = (GhostbirdNpc)Npc;
		// Once it has claimed someone it sees the clip through, whether or not they are still there.
		return npc.Victim is null && (!BaseNpc.IsLiveTarget( Target ) || npc.Claimed( Target ));
	}
}

/// <summary>Goes to where someone was, and looks around.</summary>
internal sealed class SearchSchedule : BaseSchedule
{
	public Vector3 Place { get; set; }
	public float Speed { get; set; }
	public float Look { get; set; }
	public bool TurnFirst { get; set; }
	public override int Priority => SchedulePriorities.Ambient;

	protected override void OnStart()
	{
		((GhostbirdNpc)Npc).Looking();
		if ( TurnFirst ) AddTask( new TurnTask( Place ) );
		AddTask( new MoveToTask( Place, 40 ) { Speed = Speed } );
		AddTask( new LookAroundTask( Look ) );
	}

	protected override bool ShouldCancel()
	{
		var npc = (GhostbirdNpc)Npc;
		var before = npc.Awareness;
		npc.Forget();
		return npc.Awareness < before || npc.FindPrey().IsValid();
	}
}

/// <summary>What it does once it has died, which is nothing.</summary>
internal sealed class DeadSchedule : BaseSchedule
{
	public override int Priority => SchedulePriorities.Survival;
	public override bool Interruptible => false;
	protected override void OnStart() => AddTask( new WaitTask( 600 ) );
}

/// <summary>Turns to face a place.</summary>
sealed class TurnTask( Vector3 place ) : BaseTask
{
	TimeUntil end;

	protected override void OnStart() => end = 1.2f;

	protected override TaskResult OnUpdate()
	{
		var to = (place - Npc.WorldPosition).WithZ( 0 );
		if ( !to.IsNearZeroLength ) ((GhostbirdNpc)Npc).FaceYaw( Rotation.LookAt( to.Normal ).Yaw() );
		return end ? TaskResult.Success : TaskResult.Running;
	}
}

/// <summary>Turns this way and that, muttering.</summary>
sealed class LookAroundTask( float seconds ) : BaseTask
{
	TimeUntil end, turn, mutter;
	float yaw;

	protected override void OnStart() => (end, turn, mutter, yaw) = (seconds, 0.5f, 1, Npc.WorldRotation.Yaw());

	protected override TaskResult OnUpdate()
	{
		var npc = (GhostbirdNpc)Npc;
		if ( turn )
		{
			turn = 1.8f;
			yaw += Game.Random.Float( 70, 150 ) * (Game.Random.Next( 2 ) == 0 ? -1 : 1);
		}
		if ( mutter )
		{
			mutter = 3.5f;
			npc.Say( Voice.Search );
		}
		npc.FaceYaw( yaw );
		return end ? TaskResult.Success : TaskResult.Running;
	}
}

sealed class FaceTask( GameObject target, float seconds ) : BaseTask
{
	TimeUntil end, peek, giveUp;
	bool peeked;

	protected override void OnStart()
	{
		(end, peek, giveUp, peeked) = (seconds, 0.6f, 3.5f, false);
		var npc = (GhostbirdNpc)Npc;
		npc.Say( Voice.Investigate );
		npc.Act = GhostbirdNpc.Lantern;
		Npc.Animation.SetLookTarget( target );
	}

	protected override TaskResult OnUpdate()
	{
		if ( !target.IsValid() ) return TaskResult.Failed;
		var npc = (GhostbirdNpc)Npc;
		npc.Face( target );
		if ( !peeked && peek && !npc.Speaking )
		{
			peeked = true;
			npc.Say( Voice.Peek );
		}
		return giveUp || end && peeked && !npc.Speaking ? TaskResult.Success : TaskResult.Running;
	}
}

sealed class ConfirmTask( GameObject target ) : BaseTask
{
	protected override TaskResult OnUpdate()
	{
		var npc = (GhostbirdNpc)Npc;
		if ( npc.Sees( target ) || npc.IsClose( target ) )
		{
			npc.Confirm( target );
			return TaskResult.Success;
		}
		// Gone before it could be sure. It will go and look.
		return TaskResult.Failed;
	}
}

/// <summary>Screams at them where it stands, until the scream is over.</summary>
sealed class ScreamTask( GameObject target ) : BaseTask
{
	TimeUntil giveUp, tell;
	bool silent, told;

	protected override void OnStart()
	{
		(giveUp, tell, told) = (6, 1, false);
		silent = !((GhostbirdNpc)Npc).StartScream();
	}

	protected override TaskResult OnUpdate()
	{
		if ( silent ) return TaskResult.Success;
		if ( !target.IsValid() ) return TaskResult.Failed;
		var npc = (GhostbirdNpc)Npc;
		npc.Face( target );
		bool over = giveUp || npc.ClipFinished( npc.ScreamClip );
		if ( !told && (tell || over) )
		{
			told = true;
			npc.Tell( target );
		}
		return over ? TaskResult.Success : TaskResult.Running;
	}
}

/// <summary>Raises the hand and swipes. A swing that would kill takes hold of them instead.</summary>
sealed class StrikeTask( GameObject target ) : BaseTask
{
	/// <summary>How long after the hand starts to close it can still catch someone.</summary>
	const float Late = 0.3f;

	TimeSince started;
	TimeUntil giveUp;
	bool struck;

	protected override void OnStart()
	{
		(started, giveUp, struck) = (0, 4, false);
		var npc = (GhostbirdNpc)Npc;
		npc.Act = GhostbirdNpc.Grab;
		Npc.Animation.SetLookTarget( target );
	}

	protected override TaskResult OnUpdate()
	{
		var npc = (GhostbirdNpc)Npc;
		if ( !struck )
		{
			if ( !target.IsValid() || npc.Claimed( target ) ) return TaskResult.Failed;
			npc.Face( target );
			if ( started >= GhostbirdNpc.GrabWindow && (npc.CanGrab( target ) || started >= GhostbirdNpc.GrabWindow + Late) )
			{
				struck = true;
				if ( npc.Seize( target, out bool kills ) )
				{
					npc.Say( Voice.Grab );
					if ( kills )
					{
						npc.TakeHold( target );
						return TaskResult.Success;
					}
				}
			}
		}
		return struck && (giveUp || npc.ClipFinished( npc.GrabClip )) ? TaskResult.Success : TaskResult.Running;
	}
}

/// <summary>Picks up the one it has hold of and ends them, at the times the clip says.</summary>
sealed class LiftTask : BaseTask
{
	TimeUntil giveUp;
	string clip;
	bool lifted, snapped, killed;

	protected override void OnStart()
	{
		(lifted, snapped, killed, clip) = (false, false, false, null);
		var npc = (GhostbirdNpc)Npc;
		if ( !npc.Carried.IsValid() ) return;
		giveUp = 10;
		clip = npc.LiftClip;
		npc.Act = GhostbirdNpc.Lift;
	}

	protected override TaskResult OnUpdate()
	{
		var npc = (GhostbirdNpc)Npc;
		if ( clip is null || !killed && !npc.Carried.IsValid() ) return TaskResult.Success;
		var sequence = npc.Renderer.Sequence;
		bool over = giveUp || npc.ClipFinished( clip );
		float time = sequence.Name == clip ? sequence.Time : 0;
		bool blows = npc.BlowsOut;

		if ( !lifted && time >= GhostbirdNpc.Cue( clip, "Anim_LiftPlayer", 0.7f ) )
		{
			lifted = true;
			npc.PickUp();
		}
		if ( !snapped && !blows && time >= GhostbirdNpc.Cue( clip, "Anim_SnapNeck_Audio", 2.07f ) )
		{
			snapped = true;
			npc.Say( Voice.Snap );
		}
		if ( !killed && (over || time >= GhostbirdNpc.Cue( clip, blows ? "Anim_BlowOut_Extinguish" : "Anim_SnapNeck", 2.2f )) )
		{
			killed = true;
			npc.Finish();
		}
		return over ? TaskResult.Success : TaskResult.Running;
	}
}
