using System;

namespace Soma;

/// <summary>
/// Per-creature numbers lifted from the SOMA agent scripts (agent_deepsea_suit.hps, agent_flesher.hps, ...).
/// Speeds are metres per second, distances metres, angles degrees. Speed order is Walk, Fast, Jog, Run;
/// scripts that name them differently were mapped onto that order (noted per profile).
/// </summary>
public sealed class SomaBehaviorProfile
{
	public string Name;
	public float Fov = 120f;
	public float Sight = 15f;

	/// <summary>Metres at which a running player is heard; a walking player is heard at 40% of that.</summary>
	public float HearDistance = 8f;

	public float Walk = 0.7f, Fast = 1.5f, Jog = 2.5f, Run = 4.5f;

	/// <summary>Animation swap thresholds (HPL3 SetWalkToRunSpeed / SetRunToWalkSpeed).</summary>
	public float WalkToRun = 3f, RunToWalk = 2.4f;

	/// <summary>How long it stares at the player after noticing, before it hunts or searches (seconds, min/max).</summary>
	public float SpottedMin = 1f, SpottedMax = 3f;

	/// <summary>Seconds without sight of the player before a hunt becomes a search.</summary>
	public float LoseTime = 3f;

	/// <summary>Seconds a search lasts before the creature goes back to its idle behaviour (min/max).</summary>
	public float SearchMin = 12f, SearchMax = 25f;

	public float AttackDistance = 1.3f;
	public float AttackCooldown = 2f;

	/// <summary>Health removed per hit.</summary>
	public float AttackDamage = 35f;

	/// <summary>Seconds from the start of the swing to the damage.</summary>
	public float AttackHitDelay = 0.4f;

	/// <summary>Follows the player from the start instead of wandering (Robot_Upsilon_Transformers).</summary>
	public bool AlwaysFollow;

	/// <summary>Flickers in and out of view (Flesher_Ross): visible 1-3 s, invisible 0.25-0.75 s.</summary>
	public bool Glimpse;

	/// <summary>Wanders and reacts to the player but never hunts. Used for the ordinary humanoid NPCs.</summary>
	public bool Passive;
}

public static class SomaBehaviorProfiles
{
	static string Norm( string s ) => new string( (s ?? "").Where( char.IsLetterOrDigit ).Select( char.ToLowerInvariant ).ToArray() );

	/// <summary>The profile for an entity type from EntityTypes.cfg, or null when the type has no hostile behaviour.</summary>
	public static SomaBehaviorProfile For( string entityType )
	{
		var t = Norm( entityType );
		if ( t.Length == 0 || t.Contains( "swimbot" ) ) return null;

		// Order matters: the more specific names first.
		if ( t.Contains( "flesherross" ) )
			return new() { Name = "FlesherRoss", Fov = 100, Sight = 6, Walk = 0.7f, Fast = 1.45f, Jog = 1.45f, Run = 4.2f, Glimpse = true };
		if ( t.Contains( "flesher" ) )
			return new() { Name = "Flesher", Fov = 360, Sight = 300, Walk = 0.7f, Fast = 1.45f, Jog = 1.45f, Run = 4.2f };
		if ( t.Contains( "deepseasuit" ) )
			return new() { Name = "DeepseaSuit", Fov = 160, Sight = 30, Walk = 0.6f, Fast = 1.9f, Jog = 3.2f, Run = 5.8f, WalkToRun = 3.9f, RunToWalk = 3.7f, SpottedMin = 1f, SpottedMax = 3f };
		if ( t.Contains( "infectedrobot" ) )
			// Script order is 0.8 / 1.6 / 1.2 / run 4.2; mapped to Walk, Fast, Jog, Run.
			return new() { Name = "InfectedRobot", Fov = 80, Sight = 20, Walk = 0.8f, Fast = 1.2f, Jog = 1.6f, Run = 4.2f };
		if ( t.Contains( "puppet" ) )
			return new() { Name = "Puppet", Fov = 360, Sight = 15, Walk = 0.7f, Fast = 1.5f, Jog = 3.4f, Run = 6.3f };
		if ( t.Contains( "remade" ) || t.Contains( "robothead" ) )
			// Has its own brain (SomaRemade).
			return new() { Name = "Remade", Fov = 130, Sight = 20, HearDistance = 1f, Walk = 0.6f, Fast = 1.2f, Jog = 1.0f, Run = 6.2f, WalkToRun = 2.1f, RunToWalk = 1.9f, AttackDistance = 1.8f, AttackDamage = 30f };
		if ( t.Contains( "theta" ) )
			return new() { Name = "ThetaConstruct", Fov = 90, Sight = 10, Walk = 0.8f, Fast = 1.45f, Jog = 2.75f, Run = 2.75f };
		if ( t.Contains( "crawler" ) )
			return new() { Name = "ConstructCrawler", Fov = 120, Sight = 15, Walk = 0.5f, Fast = 0.7f, Jog = 0.7f, Run = 0.7f, WalkToRun = 1.5f, RunToWalk = 1.3f };
		if ( t.Contains( "fixedhuman" ) )
			return new() { Name = "FixedHuman", Fov = 360, Sight = 2, Walk = 0.9f, Fast = 1.45f, Jog = 1.75f, Run = 5.55f, WalkToRun = 1.5f, RunToWalk = 1.3f };
		if ( t.Contains( "transformer" ) )
			return new() { Name = "UpsilonTransformer", Fov = 120, Sight = 15, Walk = 1.2f, Fast = 1.8f, Jog = 3.2f, Run = 4.5f, WalkToRun = 1.5f, RunToWalk = 1.3f, AlwaysFollow = true, AttackDistance = 1.5f };

		return null;
	}

	/// <summary>
	/// Fallback when the entity type is missing or unknown: guess from the entity file name
	/// (Flesher_Ross ships as devil.ent, the deepsea monster as deepsea_diver_monster.ent).
	/// </summary>
	public static SomaBehaviorProfile ForFile( string path )
	{
		var f = Norm( System.IO.Path.GetFileNameWithoutExtension( path ) );
		if ( f.Contains( "devil" ) || f.Contains( "ross" ) ) return For( "FlesherRoss" );
		if ( f.Contains( "flesher" ) ) return For( "Flesher" );
		if ( f.Contains( "deepsea" ) && f.Contains( "monster" ) ) return For( "DeepseaSuit" );
		if ( f.Contains( "puppet" ) || f.Contains( "akers" ) || f.Contains( "proxy" ) ) return For( "Puppet" );
		if ( f.Contains( "remade" ) || f.Contains( "robothead" ) ) return For( "Remade" );
		if ( f.Contains( "crawler" ) ) return For( "ConstructCrawler" );
		if ( f.Contains( "theta" ) ) return For( "ThetaConstruct" );
		if ( f.Contains( "infected" ) && f.Contains( "robot" ) ) return For( "InfectedRobot" );
		if ( f.Contains( "transformer" ) ) return For( "Transformer" );
		return null;
	}
}

/// <summary>
/// The hostile monster brain shared by the ground agents (Agent_Humanoid based scripts). Every script follows the same arc:
/// wander or patrol, hear something and investigate, see the player and stare, hunt, lose them and search, give up.
/// The numbers come from <see cref="SomaBehaviorProfile"/>. Robothead has her own brain, <see cref="SomaRemade"/>.
/// </summary>
public sealed class SomaHunter : Component
{
	const float M = SomaEntity.Metre;

	public enum Mode { Wander, Investigate, Spotted, Hunt, Search, Follow }

	/// <summary>Saved with the prefab. The profile object itself isn't serialised, so it is looked up again from this name.</summary>
	[Property] public string ProfileName { get; set; }

	SomaBehaviorProfile profile;
	public SomaBehaviorProfile Profile
	{
		get => profile ??= SomaBehaviorProfiles.For( ProfileName );
		set { profile = value; ProfileName = value?.Name; }
	}
	[Property] public string NoticeAnimation { get; set; }
	[Property] public string AttackAnimation { get; set; }
	[Property] public float WanderRadius { get; set; } = 700f;

	public Mode State { get; private set; } = Mode.Wander;
	public event Action<GameObject> Attacked;

	SomaCharMover mover;
	SomaAgent agent;
	SomaNpcAnimator animator;
	SkinnedModelRenderer renderer;

	Vector3 home;
	Vector3 lastKnown;
	Vector3 soundPos;
	SomaTarget target;
	TimeUntil swingHit;
	bool swinging;

	TimeUntil stateEnd;
	TimeUntil nextRepath;
	TimeUntil nextWander;
	TimeSince sinceSeen;
	TimeUntil attackReady;
	TimeUntil glimpseSwitch;
	bool investigateWalking;
	bool attacking;
	bool warned;

	// Speed state indices into SomaCharMover.SpeedStates.
	const int Walk = 0, Fast = 1, Jog = 2, Run = 3;

	/// <summary>The SpeedStates array a mover needs for this profile.</summary>
	public static float[] SpeedsFor( SomaBehaviorProfile p ) => new[] { p.Walk * M, p.Fast * M, p.Jog * M, p.Run * M };

	protected override void OnStart()
	{
		mover = GetComponent<SomaCharMover>();
		agent = GetComponent<SomaAgent>();
		animator = GetComponent<SomaNpcAnimator>();
		renderer = animator.IsValid() ? animator.Renderer : null;
		home = WorldPosition;
		Log.Info( $"[SOMA] {GameObject.Name}: hunter started, profile={Profile?.Name ?? "NONE"} mover={mover.IsValid()} agent={agent.IsValid()} nav={GetComponent<NavMeshAgent>().IsValid()} camera={Scene.Camera.IsValid()}" );
		Enter( Profile?.AlwaysFollow == true ? Mode.Follow : Mode.Wander );
	}

	protected override void OnUpdate()
	{
		if ( IsProxy || !Networking.IsHost ) return;

		// Killed: BaseNpc removes itself and leaves this object as the ragdoll.
		if ( !GetComponent<SomaNpc>().IsValid() )
		{
			if ( animator.IsValid() ) animator.Enabled = false;
			if ( agent.IsValid() ) agent.Enabled = false;
			if ( GetComponent<SomaHeadTracker>() is { } head ) head.Enabled = false;
			if ( renderer.IsValid() ) renderer.Enabled = true;
			Enabled = false;
			return;
		}

		if ( Profile == null || !mover.IsValid() || !agent.IsValid() )
		{
			if ( !warned ) { warned = true; Log.Warning( $"[SOMA] {GameObject.Name}: hunter can't run (profile={Profile != null} mover={mover.IsValid()} agent={agent.IsValid()})" ); }
			return;
		}
		if ( !SomaPerception.For( GameObject ).TryGetTarget( out target ) )
		{
			// Nobody left alive to hunt.
			swinging = false;
			if ( State is not (Mode.Wander or Mode.Follow) ) Enter( Mode.Wander );
			if ( State == Mode.Wander ) UpdateWander( Vector3.Zero, float.MaxValue, false );
			return;
		}

		var player = target.Feet;

		var flat = (player - WorldPosition).WithZ( 0 );
		var distance = flat.Length / M;
		var seen = agent.PlayerDetected;
		if ( seen ) { lastKnown = player; sinceSeen = 0; }

		UpdateGlimpse();
		UpdateHearing( seen );

		switch ( State )
		{
			case Mode.Wander: UpdateWander( player, distance, seen ); break;
			case Mode.Follow: UpdateFollow( player, distance, seen ); break;
			case Mode.Investigate: UpdateInvestigate( player, seen ); break;
			case Mode.Spotted: UpdateSpotted( player, seen ); break;
			case Mode.Hunt: UpdateHunt( player, distance, seen ); break;
			case Mode.Search: UpdateSearch( player, seen ); break;
		}
	}

	// ---- States ------------------------------------------------------------------------------------------------

	void Enter( Mode mode )
	{
		if ( mode != State ) Log.Info( $"[SOMA] {GameObject.Name}: {State} -> {mode}" );
		State = mode;
		mover.StopTurning();
		attacking = false;
		swinging = false;

		switch ( mode )
		{
			case Mode.Wander:
				mover.SetSpeedState( Walk );
				nextWander = Game.Random.Float( 1f, 3f );
				agent.SightRangeMul = 1f;
				break;

			case Mode.Follow:
				mover.SetSpeedState( Fast );
				nextRepath = 0f;
				break;

			case Mode.Investigate:
				// The script pauses a moment to react before walking towards the sound.
				mover.StopMoving( false );
				mover.TurnToPos( soundPos );
				investigateWalking = false;
				stateEnd = 2f;
				break;

			case Mode.Spotted:
				// Stop, face the player, play the notice clip, and stare for a bit.
				mover.StopMoving( false );
				mover.TurnToPos( lastKnown );
				stateEnd = Game.Random.Float( Profile.SpottedMin, MathF.Max( Profile.SpottedMin, Profile.SpottedMax ) );
				if ( animator.IsValid() && animator.HasAnimation( NoticeAnimation ) ) animator.PlayExtra( NoticeAnimation, null );
				agent.SightRangeMul = 2f;
				break;

			case Mode.Hunt:
				mover.SetSpeedState( Run );
				nextRepath = 0f;
				attackReady = 0.5f;
				agent.SightRangeMul = 2f;
				break;

			case Mode.Search:
				mover.SetSpeedState( Fast );
				mover.MoveToPos( lastKnown.WithZ( WorldPosition.z ) );
				stateEnd = Game.Random.Float( Profile.SearchMin, MathF.Max( Profile.SearchMin, Profile.SearchMax ) );
				agent.SightRangeMul = 1.5f;
				break;
		}
	}

	void UpdateWander( Vector3 player, float distance, bool seen )
	{
		if ( seen ) { Enter( Mode.Spotted ); return; }
		if ( !mover.Moving && nextWander )
		{
			var angle = Game.Random.Float( 0f, MathF.PI * 2f );
			var radius = Game.Random.Float( WanderRadius * 0.3f, WanderRadius );
			mover.SetSpeedState( Walk );
			mover.MoveToPos( home + new Vector3( MathF.Cos( angle ), MathF.Sin( angle ), 0f ) * radius );
			nextWander = Game.Random.Float( 3f, 8f );
		}
	}

	/// <summary>Robot_Upsilon_Transformers: always walks towards the player and dashes when close and seen.</summary>
	void UpdateFollow( Vector3 player, float distance, bool seen )
	{
		var dash = seen && distance < 5f;
		mover.SetSpeedState( dash ? Run : Fast );

		if ( swinging || distance <= Profile.AttackDistance ) { StopAndAttack( player ); return; }
		if ( nextRepath ) { mover.MoveToPos( player.WithZ( WorldPosition.z ) ); nextRepath = 0.5f; }
	}

	void UpdateInvestigate( Vector3 player, bool seen )
	{
		if ( seen ) { Enter( Mode.Spotted ); return; }

		if ( !investigateWalking )
		{
			mover.TurnToPos( soundPos );
			if ( stateEnd )
			{
				investigateWalking = true;
				mover.SetSpeedState( Fast );
				mover.MoveToPos( soundPos.WithZ( WorldPosition.z ) );
				stateEnd = 12f; // give up if it never gets there
			}
			return;
		}

		if ( !mover.Moving || stateEnd ) Enter( Mode.Wander );
	}

	void UpdateSpotted( Vector3 player, bool seen )
	{
		mover.TurnToPos( seen ? player : lastKnown );
		if ( !stateEnd ) return;
		Enter( seen ? Mode.Hunt : Mode.Search );
	}

	void UpdateHunt( Vector3 player, float distance, bool seen )
	{
		// Run while the player is seen, jog after them once lost.
		mover.SetSpeedState( seen ? Run : Jog );

		if ( swinging || (distance <= Profile.AttackDistance && seen) ) { StopAndAttack( player ); return; }

		if ( attacking )
		{
			if ( attackReady ) attacking = false; else return;
		}

		if ( nextRepath )
		{
			mover.MoveToPos( (seen ? player : lastKnown).WithZ( WorldPosition.z ) );
			nextRepath = 0.25f;
		}

		if ( !seen && sinceSeen > Profile.LoseTime ) Enter( Mode.Search );
	}

	void StopAndAttack( Vector3 player )
	{
		mover.StopMoving( true );
		mover.TurnToPos( player );

		if ( swinging )
		{
			if ( swingHit ) FinishSwing( player );
			return;
		}

		if ( !attackReady ) return;
		if ( !SomaPlayers.LineOfSight( Scene, GameObject, WorldPosition + Vector3.Up * 50f, target.Eye ) ) return;

		attackReady = Profile.AttackCooldown;
		attacking = true;
		swinging = true;
		swingHit = Profile.AttackHitDelay;
		if ( animator.IsValid() && animator.HasAnimation( AttackAnimation ) ) animator.PlayExtra( AttackAnimation, null );
	}

	void FinishSwing( Vector3 player )
	{
		swinging = false;

		// Stepping back during the wind up dodges it.
		var offset = player - WorldPosition;
		if ( offset.WithZ( 0 ).Length > Profile.AttackDistance * M * 1.3f || MathF.Abs( offset.z ) > 72f ) return;

		Attacked?.Invoke( target.Object );
		if ( SomaPlayers.Damage( target, GameObject, Profile.AttackDamage ) )
			Log.Info( $"[SOMA] {GameObject.Name}: hit {target.Object.Name} for {Profile.AttackDamage}" );
	}

	void UpdateSearch( Vector3 player, bool seen )
	{
		if ( seen ) { Enter( Mode.Spotted ); return; }
		if ( stateEnd ) Enter( Profile.AlwaysFollow ? Mode.Follow : Mode.Wander );
	}

	// ---- Helpers -----------------------------------------------------------------------------------------------

	/// <summary>Footsteps and landings send it to look; so does gunfire from much further off.</summary>
	void UpdateHearing( bool seen )
	{
		var near = Profile.HearDistance;
		if ( !SomaPerception.For( GameObject ).Listen( near * 0.4f, near, near * 1.2f, 50f, out var noise ) || seen ) return;

		switch ( State )
		{
			case Mode.Wander:
				soundPos = noise.Position;
				Enter( Mode.Investigate );
				break;
			case Mode.Investigate:
			case Mode.Search:
				soundPos = lastKnown = noise.Position;
				mover.MoveToPos( noise.Position.WithZ( WorldPosition.z ) );
				break;
		}
	}

	/// <summary>Being shot or hit: straight after whoever did it.</summary>
	public void OnAttacked( GameObject attacker )
	{
		if ( !Enabled || !mover.IsValid() || !agent.IsValid() || Profile == null ) return;

		SomaPerception.For( GameObject ).ReportAttack( attacker );
		agent.RevealPlayerPos();
		lastKnown = attacker.WorldPosition;
		sinceSeen = 0;
		if ( State is not (Mode.Hunt or Mode.Follow) ) Enter( Mode.Hunt );
	}

	/// <summary>Flesher_Ross: visible for 1 to 3 seconds, then invisible for a quarter to three quarters of a second.</summary>
	void UpdateGlimpse()
	{
		if ( !Profile.Glimpse || !renderer.IsValid() || !glimpseSwitch ) return;
		var show = !renderer.Enabled;
		renderer.Enabled = show;
		glimpseSwitch = show ? Game.Random.Float( 1f, 3f ) : Game.Random.Float( 0.25f, 0.75f );
	}
}
