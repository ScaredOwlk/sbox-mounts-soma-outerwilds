using System;

namespace Soma;

/// <summary>
/// Port of agent_remade.hps (Robothead). Same states, timers and thresholds as the script:
/// Idle (hidden) -> Dormant (wakes in stages) -> Aggressive -> Hunt -> Search / Investigate.
///
/// Voices and music are handled by SomaVoice. Left out: screen distortion, doors, Retreat, flashlight messages and
/// "exploration mode" (SOMA's Safe Mode).
/// </summary>
public sealed class SomaRemade : Component
{
	const float M = SomaEntity.Metre;

	public enum Mode { Idle, Dormant, Aggressive, Investigate, Search, Hunt }

	/// <summary>Her scream as she wakes up, from her own bank.</summary>
	const string AwakenScream = "bank:NPC_Creatures_Vocalisations_Robothead/robothead_scream_01";

	/// <summary>(pose she was in, pose she goes to) -> the clip between them, from robothead.ent.</summary>
	static readonly Dictionary<(string, string), string> Transitions = new()
	{
		[("dormant", "dormant_awaken_stage01")] = "dormant_to_dormant_awaken_stage01",
		[("dormant_awaken_stage01", "dormant_awaken_stage02")] = "dormant_awaken_stage01_to_stage02",
		[("dormant_awaken_stage02", "dormant_awaken_stage03")] = "dormant_awaken_stage02_to_stage03",
	};

	// Speed states, in the script's eRemadeSpeed order.
	const int Walk = 0, FastWalk = 1, Investigate = 2, Run = 3;

	[Property] public float WalkSpeedMul { get; set; } = 1f;
	[Property] public float RunSpeedMul { get; set; } = 1f;

	/// <summary>Health removed per hit. The script's AttackDamage 0.3 of a full health bar.</summary>
	[Property] public float AttackDamage { get; set; } = 30f;

	[Property] public float AttackDistance { get; set; } = 1.8f * M;

	/// <summary>Seconds from the start of the swing to the damage.</summary>
	[Property] public float AttackHitDelay { get; set; } = 0.4f;

	/// <summary>After a hit she leaves the player alone for this long, which is the chance to get away.</summary>
	[Property] public float RecoverTime { get; set; } = 6f;

	/// <summary>Like the original, she disappears once the player is far away and not looking.</summary>
	[Property] public bool VanishWhenFar { get; set; } = true;

	public Mode State { get; private set; } = Mode.Idle;

	/// <summary>0 asleep, 1 to 3 stirring, 4 awake.</summary>
	public int AwakeStage { get; private set; }

	/// <summary>Raised when the awake stage changes, for hooking up effects and sounds.</summary>
	public event Action<int> AwakeStageChanged;

	public float[] Speeds => new[] { 0.6f * M * WalkSpeedMul, 1.2f * M * WalkSpeedMul, 1.0f * M * WalkSpeedMul, 6.2f * M * RunSpeedMul };

	SomaCharMover mover;
	SomaAgent agent;
	SomaNpcAnimator animator;
	SomaHeadTracker head;
	SomaBarkMachine bark;
	SomaNpc npc;
	SomaEffects effects;
	bool headTracks;

	SomaTarget target;
	Vector3 lastKnown;
	bool detected;
	float distance; // metres to the player
	float playerSpeed; // on SOMA's scale, see SomaSpeed

	string pose; // the dormant pose currently playing
	string wantPose; // the pose the brain asked for last
	bool inTransition, awakenAfter;
	TimeUntil transitionEnd; // failsafe if a clip never reports finishing
	TimeSince sinceState;
	TimeSince sinceScream = 100f;
	TimeUntil recovered; // false while the player is recovering from a hit

	// Dormant
	float awakeCount, awakeStageMax, closestDistance, reactToStimuli, reactToMovement, playerMoveCount, stageLock;
	bool awakened;
	TimeUntil nextDistanceCheck;
	TimeUntil awakenTimeout;

	// Tuning on top of the script's numbers
	const float Detection = 1.6f; // how much faster she wakes, and how much further away she sees and hears
	const float StageHold = 2.5f; // seconds each stage lasts at least
	const float SearchTime = 45f; // the script gives up after 8
	const float Decay = 0.25f * 0.85f; // how fast the awake count drains; the script uses 0.25

	// Aggressive / Hunt
	float huntCount, goToSearchCount;
	bool firstAggressive = true;
	TimeUntil nextPath;
	TimeUntil loseTimer;
	bool losing;

	// Attack
	bool swinging;
	TimeUntil swingHit;
	TimeUntil attackReady;

	// Investigate
	Vector3 investigateGoal;
	int investigatePrio;
	bool investigateWalking, lookingAtSource;
	TimeUntil investigateTimer;

	TimeUntil gunfire; // still ringing in her ears until this runs out

	// Search
	bool searchMoving;
	TimeUntil searchTimer;
	TimeUntil searchEnd;

	protected override void OnStart()
	{
		mover = GetComponent<SomaCharMover>();
		agent = GetComponent<SomaAgent>();
		animator = GetComponent<SomaNpcAnimator>();
		head = GetComponent<SomaHeadTracker>();
		bark = GetComponent<SomaBarkMachine>();
		npc = GetComponent<SomaNpc>();

		if ( !mover.IsValid() || !agent.IsValid() || !animator.IsValid() || !npc.IsValid() )
		{
			Log.Warning( $"[SOMA] {GameObject.Name}: Robothead brain is missing components, disabled." );
			Enabled = false;
			return;
		}

		headTracks = head.IsValid() && head.Tracking;

		// The script's effect base colour: scales her glow (illumination) with her state.
		effects = GetComponent<SomaEffects>();
		if ( !effects.IsValid() ) effects = GameObject.AddComponent<SomaEffects>();
		Glow( 0.1f, 0f );
		mover.SpeedStates = Speeds;
		agent.DetectionMemory = 1f;

		Log.Info( $"[SOMA] {GameObject.Name}: Robothead brain started" );
		Enter( Mode.Idle );
	}

	protected override void OnUpdate()
	{
		if ( IsProxy || !Networking.IsHost ) return;
		if ( inTransition && transitionEnd ) EndTransition();

		// Killed: BaseNpc removes itself and leaves this object as the ragdoll.
		if ( !npc.IsValid() ) { Die(); return; }

		var found = SomaPerception.For( GameObject ).TryGetTarget( out target );
		if ( !found )
		{
			if ( State != Mode.Dormant && State != Mode.Idle ) Enter( Mode.Dormant );
			return;
		}

		distance = (target.Feet - WorldPosition).Length / M;
		playerSpeed = SomaSpeed( target );
		detected = agent.PlayerDetected;
		if ( detected ) lastKnown = target.Feet;

		UpdateNoise();

		switch ( State )
		{
			case Mode.Idle: UpdateIdle(); break;
			case Mode.Dormant: UpdateDormant(); break;
			case Mode.Aggressive: UpdateAggressive(); break;
			case Mode.Investigate: UpdateInvestigate(); break;
			case Mode.Search: UpdateSearch(); break;
			case Mode.Hunt: UpdateHunt(); break;
		}
	}

	// ---------------------------------------------------------------- script entry points

	public void ForceIdle() => Enter( Mode.Idle );

	public void ForceHunt()
	{
		agent.RevealPlayerPos();
		lastKnown = target.Feet;
		if ( State != Mode.Hunt ) Enter( Mode.Hunt );
	}

	public void UnlessHuntingGoAggressive()
	{
		agent.RevealPlayerPos();
		lastKnown = target.Feet;
		if ( State != Mode.Hunt ) Enter( Mode.Aggressive );
	}

	/// <summary>Shooting (or hitting) her sets her on whoever did it at once, whatever she was doing.</summary>
	public void OnAttacked( GameObject attacker )
	{
		if ( !Enabled || !mover.IsValid() ) return;

		var senses = SomaPerception.For( GameObject );
		senses.ReportAttack( attacker );
		senses.TryGetTarget( out target );
		agent.RevealPlayerPos();
		lastKnown = attacker.WorldPosition;
		if ( State == Mode.Hunt ) return;

		// Shot: no waiting for a transition to finish or a stage to be reached, straight to hostile.
		CancelTransition();
		recovered = 0f;
		awakened = true;
		SetVisible( true );
		animator.StopExtra();
		Enter( Mode.Hunt );
	}

	// ---------------------------------------------------------------- state changes

	void Enter( Mode mode )
	{
		var previous = State;
		if ( previous == mode && mode != Mode.Idle ) return;

		// The script bounces straight back to Aggressive while the player is still recovering from a hit.
		if ( mode == Mode.Hunt && !recovered )
		{
			Enter( Mode.Aggressive );
			return;
		}

		Leave( previous );
		State = mode;
		sinceState = 0;
		if ( previous != mode ) Log.Info( $"[SOMA] {GameObject.Name}: {previous} -> {mode}" );

		switch ( mode )
		{
			case Mode.Idle:
				StopWalking();
				animator.SetMain( null );
				if ( VanishWhenFar ) SetVisible( false );
				break;

			case Mode.Dormant: EnterDormant(); break;

			case Mode.Aggressive:
				SetSenses( fovMul: 1f, sightMul: 2f );
				agent.RevealPlayerPos();
				lastKnown = target.Feet;
				SetWalkAnimation( "walk_agressive" );
				mover.SetSpeedState( FastWalk );
				MoveTo( lastKnown );
				nextPath = 0.2f;
				Glow( 1.5f, 1f );
				// Straight out of her sleep the awakening scream has just played.
				if ( !(previous == Mode.Dormant && awakened) ) Scream( "aggressive_scream_short", 1f, 4 );
				huntCount = 0f;
				goToSearchCount = 0f;
				break;

			case Mode.Investigate:
				SetSenses( 1f, 1f );
				StopWalking();
				mover.SetSpeedState( Investigate );
				investigateWalking = false;
				lookingAtSource = false;
				investigateTimer = Game.Random.Float( 1f, 2f );
				Scream( "erratic_breathing", 2f, 2 );
				break;

			case Mode.Search:
				SetSenses( 1f, 1f );
				StopWalking();
				agent.ResetPlayerDetectionState();
				detected = false;
				mover.TurnToPos( target.Feet );
				SetWalkAnimation( "walk_search" );
				mover.SetSpeedState( Walk );
				Glow( 1.5f, 1f );
				// Head straight for where she lost you instead of standing about first.
				MoveTo( lastKnown );
				searchMoving = true;
				searchTimer = 8f;
				searchEnd = SearchTime;
				break;

			case Mode.Hunt:
				SetSenses( 4f, 2f );
				Glow( 1.5f, 1f ); // shot straight out of her sleep skips Aggressive, so brighten here too
				SetWalkAnimation( "walk_agressive" );
				mover.SetSpeedState( Run );
				lastKnown = target.Feet;
				MoveTo( lastKnown );
				nextPath = 0.1f;
				losing = false;
				attackReady = 0.3f;
				Scream( "loud_scream", 1f, 5 );
				break;
		}
	}

	void Leave( Mode mode )
	{
		mover.StopTurning();
		swinging = false;

		switch ( mode )
		{
			case Mode.Idle:
				SetVisible( true );
				break;

			case Mode.Dormant:
				animator.UseMovementAnimations = true;
				animator.StopExtra();
				animator.SetMain( null );
				pose = wantPose = null;
				CancelTransition();
				if ( head.IsValid() ) head.Tracking = headTracks;
				SetStage( 0 );
				break;

			case Mode.Aggressive:
				firstAggressive = false;
				break;

			case Mode.Hunt:
				StopWalking();
				break;
		}
	}

	// ---------------------------------------------------------------- Idle

	void UpdateIdle()
	{
		if ( distance < 18.5f * Detection || detected || PlayerCanSeeMe() )
			Enter( Mode.Dormant );
	}

	// ---------------------------------------------------------------- Dormant

	void EnterDormant()
	{
		StopWalking();
		animator.StopExtra();
		animator.UseMovementAnimations = false;
		pose = wantPose = null;
		CancelTransition();
		Glow( 0.1f, 0f );
		PlayPose( "dormant" );
		if ( head.IsValid() ) head.Tracking = false;
		SetSenses( 3f, 1f );

		awakeCount = 0f;
		awakeStageMax = -1f;
		closestDistance = 9999f;
		reactToStimuli = 0f;
		reactToMovement = 0f;
		playerMoveCount = 0f;
		stageLock = 0f;
		awakened = false;
		nextDistanceCheck = 2f;
		SetStage( 0 );
	}

	void UpdateDormant()
	{
		var dt = Time.Delta;

		if ( awakened )
		{
			mover.TurnToPos( target.Feet );
			if ( awakenTimeout ) Enter( Mode.Aggressive ); // in case the clip never reports finishing
			return;
		}

		if ( nextDistanceCheck )
		{
			nextDistanceCheck = 2f;
			if ( distance > 23f * Detection && !detected && !PlayerCanSeeMe() ) { Enter( Mode.Idle ); return; }
		}

		playerMoveCount = Approach( playerMoveCount, playerSpeed > 0.5f ? 10f : 0f, dt );
		if ( reactToStimuli > 0f ) reactToStimuli -= dt;
		if ( reactToMovement > 0f ) reactToMovement -= dt;

		var forceChange = !gunfire;

		if ( agent.SensesActive && recovered )
		{
			// Coming closer
			if ( distance < 3.5f * Detection && distance < closestDistance && reactToStimuli <= 0f )
			{
				closestDistance = distance;
				awakeCount += 1f * Detection;
				reactToStimuli = 2f;
			}

			// Far too close, or running nearby
			if ( distance < 1.5f * Detection || (distance < 4f * Detection && playerSpeed > 2.5f) || (distance < 12f * Detection && playerSpeed > 3.25f) )
			{
				awakeCount += 5f * Detection;
				awakeStageMax = 5f;
				if ( playerSpeed > 2.5f && distance < 8f * Detection )
				{
					stageLock = MathF.Min( stageLock, 1f ); // hurries her up, without skipping
					forceChange = true;
				}
			}

			// Seen moving
			if ( detected && reactToMovement <= 0f &&
				((playerSpeed > 1.1f && distance < 7f * Detection && playerMoveCount > 3f) ||
				 (playerSpeed > 2.5f && distance < 10f * Detection && playerMoveCount > 1f)) )
			{
				awakeCount += 2f * Detection;
				reactToMovement = 1f;
			}
		}

		if ( awakeCount > 0f ) awakeCount -= dt * Decay;

		if ( stageLock <= 0f )
		{
			var previous = AwakeStage;

			// Always one step at a time: 1, 2, 3, then awake.
			var next = AwakeStage + 1;
			var reach = (13.5f - next) * Detection; // 12.5, 11.5 and 10.5 m in the script

			if ( AwakeStage == 3 && awakeCount > 4f && (distance < 6.35f * Detection || forceChange) )
			{
				Awaken();
				return;
			}

			if ( AwakeStage < 3 && awakeCount > AwakeStage + 0.9f && (distance < reach || forceChange) )
			{
				StirTo( next, $"stage{next}" );
			}
			else if ( AwakeStage > 0 && awakeCount < 0.2f )
			{
				SetStage( 0 );
				PlayPose( "dormant" );
			}
			else if ( AwakeStage > 1 && awakeCount < 1.2f )
			{
				SetStage( 1 );
				PlayPose( "dormant_awaken_stage01" );
				awakeCount -= 0.7f;
			}
			else if ( AwakeStage > 2 && awakeCount < 2.2f )
			{
				SetStage( 2 );
				PlayPose( "dormant_awaken_stage02" );
				awakeCount -= 0.7f;
			}

			if ( previous != AwakeStage )
			{
				stageLock = StageHold;
				if ( AwakeStage == 0 )
				{
					awakeStageMax = -1f;
					closestDistance = 9999f;
				}
				else awakeStageMax = AwakeStage + 0.3f;
			}
		}
		else
		{
			stageLock -= dt;
			if ( awakeStageMax > 0f && awakeCount > awakeStageMax ) awakeCount = awakeStageMax;
		}

		if ( awakeCount > 4.1f ) awakeCount = 4f;
	}

	void StirTo( int stage, string voice )
	{
		SetStage( stage );
		PlayPose( $"dormant_awaken_stage0{stage}" );
		Scream( voice, 1f, stage ); // a later stage cuts off an earlier one
	}

	void Awaken()
	{
		awakened = true;
		SetStage( 4 );

		// A stage transition that is still playing finishes first.
		if ( inTransition ) { awakenAfter = true; awakenTimeout = 20f; return; }
		PlayAwakens();
	}

	void PlayAwakens()
	{
		awakenTimeout = 6f;

		// The awakening scream, straight from her bank.
		sinceScream = 0;
		if ( bark.IsValid() ) bark.PlayVoice( AwakenScream, 6 );

		if ( animator.HasAnimation( "awakens" ) )
			animator.PlayExtra( "awakens", () => { if ( State == Mode.Dormant ) Enter( Mode.Aggressive ); } );
		else
			awakenTimeout = 0.5f;
	}

	// ---------------------------------------------------------------- Aggressive

	void UpdateAggressive()
	{
		var dt = Time.Delta;

		if ( detected )
		{
			huntCount += dt;
			goToSearchCount = 0f;

			var goal = firstAggressive ? 2f : 0.5f;
			if ( recovered && (huntCount > goal || (huntCount > goal * 0.5f && distance < 4f)) )
			{
				Enter( Mode.Hunt );
				return;
			}
		}
		else
		{
			if ( huntCount > 0f ) huntCount -= dt;
			goToSearchCount += dt;
		}

		if ( goToSearchCount > 5f ) { Enter( Mode.Search ); return; }

		if ( !recovered )
		{
			StopWalking();
			mover.TurnToPos( target.Feet );
			return;
		}

		if ( nextPath )
		{
			nextPath = 0.2f;
			if ( detected ) MoveTo( lastKnown );
			else if ( !mover.Moving && sinceState > 0.5f ) Enter( Mode.Search ); // end of path, nobody there
		}
	}

	// ---------------------------------------------------------------- Investigate

	void UpdateInvestigate()
	{
		if ( detected && recovered ) { Enter( Mode.Aggressive ); return; }

		if ( lookingAtSource )
		{
			mover.TurnToPos( investigateGoal );
			if ( investigateTimer ) Enter( Mode.Search );
			return;
		}

		if ( !investigateWalking )
		{
			mover.TurnToPos( investigateGoal );
			if ( !investigateTimer ) return;

			investigateWalking = true;
			mover.SetSpeedState( Walk );
			if ( !TryProject( investigateGoal, out var point ) ) { Enter( Mode.Search ); return; }
			MoveTo( point );
			investigateTimer = 20f; // give up if she never gets there
			return;
		}

		if ( !mover.Moving || investigateTimer )
		{
			StopWalking();
			lookingAtSource = true;
			investigateTimer = Game.Random.Float( 2f, 3f );
			Scream( "rambling", 2f, 1 );
		}
	}

	// ---------------------------------------------------------------- Search

	void UpdateSearch()
	{
		if ( detected && recovered ) { Enter( Mode.Aggressive ); return; }

		if ( searchEnd )
		{
			if ( !detected && distance > 10f && !PlayerCanSeeMe() ) { Enter( Mode.Dormant ); return; }
			searchEnd = 3f;
		}

		if ( !searchMoving )
		{
			if ( !searchTimer ) return;
			SearchMove();
			searchMoving = true;
			searchTimer = Game.Random.Float( 4f, 12f );
		}
		else if ( searchTimer || !mover.Moving )
		{
			StopWalking();
			searchMoving = false;
			searchTimer = Game.Random.Float( 0.5f, 2.5f );
		}
	}

	/// <summary>One time in three she checks around herself, otherwise she closes in around the player.</summary>
	void SearchMove()
	{
		var nearSelf = Game.Random.Int( 0, 2 ) == 0;
		var centre = nearSelf ? WorldPosition : target.Feet;
		var min = nearSelf ? Game.Random.Float( 4f, 8f ) : distance * 0.6f;
		var radius = Game.Random.Float( min, min + 3f ) * M;
		var angle = Game.Random.Float( 0f, MathF.PI * 2f );

		if ( TryProject( centre + new Vector3( MathF.Cos( angle ), MathF.Sin( angle ), 0f ) * radius, out var point ) )
			MoveTo( point );
	}

	// ---------------------------------------------------------------- Hunt

	void UpdateHunt()
	{
		if ( swinging ) { UpdateSwing(); return; }

		var flat = (target.Feet - WorldPosition).WithZ( 0 );
		var inReach = flat.Length <= AttackDistance && MathF.Abs( target.Feet.z - WorldPosition.z ) < 72f;
		var facing = Vector3.Dot( mover.FacingRotation.Forward, flat.Normal ) > 0f;

		if ( inReach && facing && attackReady && SomaPlayers.LineOfSight( Scene, GameObject, WorldPosition + Vector3.Up * 50f, target.Eye ) )
		{
			StartSwing();
			return;
		}

		if ( detected ) losing = false;

		if ( nextPath )
		{
			nextPath = 0.25f;
			if ( detected || (target.Feet - WorldPosition).Length < 3f * M ) MoveTo( target.Feet );
			else if ( !mover.Moving )
			{
				if ( (lastKnown - WorldPosition).WithZ( 0 ).Length > 1.5f * M ) MoveTo( lastKnown );
				if ( !losing ) { losing = true; loseTimer = 1.5f; } // extra time to catch up
			}
		}

		if ( losing && loseTimer && !detected ) Enter( Mode.Search );
	}

	void StartSwing()
	{
		swinging = true;
		swingHit = AttackHitDelay;
		StopWalking();
		mover.TurnToPos( target.Feet );

		var clip = FindClip( "attack", "kill", "grab" );
		if ( clip != null ) animator.PlayExtra( clip, null );
	}

	void UpdateSwing()
	{
		mover.TurnToPos( target.Feet );
		if ( !swingHit ) return;

		swinging = false;
		attackReady = 1.5f;

		// Stepping back during the wind up dodges it.
		var reach = (target.Feet - WorldPosition).WithZ( 0 ).Length <= AttackDistance * 1.3f;
		if ( !reach || !SomaPlayers.Damage( target, GameObject, AttackDamage ) )
		{
			Log.Info( $"[SOMA] {GameObject.Name}: swing missed or target can't be damaged" );
			return;
		}

		Log.Info( $"[SOMA] {GameObject.Name}: hit the player for {AttackDamage}" );
		if ( !target.Controller.IsValid() ) return; // keep at an NPC until it drops
		recovered = RecoverTime;

		// _Global_PlayerAfterDamageCallback: back to sleep if that was fatal, otherwise search.
		Enter( SomaPlayers.IsDead( target ) ? Mode.Dormant : Mode.Search );
	}

	// ---------------------------------------------------------------- hearing

	/// <summary>
	/// SOMA's thresholds are written for its own player speeds, so translate: crouching is quiet (0.9),
	/// walking is 2, sprinting is 4.
	/// </summary>
	static float SomaSpeed( SomaTarget t )
	{
		var speed = t.Velocity.WithZ( 0 ).Length;
		if ( speed < 10f ) return 0f;
		if ( !t.Controller.IsValid() ) return speed / M;

		var walk = t.Controller.WalkSpeed;
		var run = MathF.Max( t.Controller.RunSpeed, walk + 1f );
		if ( t.Controller.IsDucking || speed <= t.Controller.DuckedSpeed * 1.1f ) return 0.9f;
		return speed <= walk ? 2f * speed / walk : 2f + 2f * Math.Clamp( (speed - walk) / (run - walk), 0f, 1f );
	}

	/// <summary>Footsteps, landings and gunfire, from <see cref="SomaPerception"/>.</summary>
	void UpdateNoise()
	{
		if ( !agent.SensesActive ) return;

		var keen = (State is Mode.Dormant or Mode.Investigate ? 1.5f : 1f) * Detection;
		if ( !SomaPerception.For( GameObject ).Listen( 3.2f * keen, 8f * keen, 10f * keen, 60f, out var noise ) ) return;
		if ( !recovered ) return;

		var prio = noise.Kind switch { SomaNoiseKind.Walk => 1, SomaNoiseKind.Run => 3, SomaNoiseKind.Land => 3, _ => 5 };
		if ( prio >= 5 ) gunfire = 3f;
		HearSound( noise.Position, prio );
	}

	public void HearSound( Vector3 position, int prio )
	{
		switch ( State )
		{
			case Mode.Idle:
				if ( prio >= 5 ) Enter( Mode.Dormant );
				break;

			case Mode.Dormant:
				if ( awakened || (reactToStimuli > 0f && prio < 5) ) return;
				awakeCount += (prio > 3 ? 3f : prio == 3 ? 2.5f : 2f) * Detection;
				reactToStimuli = 0.65f;
				break;

			case Mode.Search:
				// Ignore noise from where she already knows the player was.
				if ( (position - lastKnown).Length < 2f * M ) return;
				investigateGoal = position;
				investigatePrio = prio;
				Enter( Mode.Investigate );
				break;

			case Mode.Investigate:
				if ( prio <= investigatePrio ) return;
				investigatePrio = prio;
				investigateGoal = position;
				if ( !investigateWalking ) return;
				StopWalking();
				investigateWalking = false;
				lookingAtSource = false;
				investigateTimer = Game.Random.Float( 0.5f, 2f );
				break;
		}
	}

	// ---------------------------------------------------------------- helpers

	void MoveTo( Vector3 position ) => mover.MoveToPos( position );

	void StopWalking()
	{
		if ( mover.Moving ) mover.StopMoving( false );
	}

	bool TryProject( Vector3 position, out Vector3 point )
	{
		var hit = Scene.NavMesh.GetClosestPoint( position );
		point = hit ?? position;
		return hit.HasValue;
	}

	void SetSenses( float fovMul, float sightMul )
	{
		agent.SightFov = MathF.Min( 130f * fovMul, 360f );
		agent.SightRangeMul = sightMul * Detection;
	}

	void SetStage( int stage )
	{
		if ( AwakeStage == stage ) return;
		AwakeStage = stage;
		if ( State == Mode.Dormant ) Glow( 0.1f + 1.4f * stage / 4f, 1f );
		Log.Info( $"[SOMA] {GameObject.Name}: awake stage {stage}" );
		AwakeStageChanged?.Invoke( stage );
	}

	/// <summary>
	/// A looping pose used while dormant. A transition clip between two poses plays through to its end before the next
	/// change starts; the latest request waits and is applied afterwards.
	/// </summary>
	void PlayPose( string name )
	{
		wantPose = name;
		if ( !inTransition ) ApplyPose();
	}

	void ApplyPose()
	{
		var name = wantPose;
		if ( name == null || name == pose ) return;

		if ( !animator.HasAnimation( name ) )
		{
			Log.Warning( $"[SOMA] {GameObject.Name}: no '{name}' animation on this entity" );
			return;
		}

		var from = pose;
		pose = name;
		animator.SetMain( name );

		// The entity's <Transition> entries: a clip that plays once on the way from one pose to the next.
		if ( from != null && Transitions.TryGetValue( (from, name), out var transition ) && animator.HasAnimation( transition ) )
		{
			inTransition = true;
			transitionEnd = 15f;
			Log.Info( $"[SOMA] {GameObject.Name}: transition '{transition}'" );
			animator.PlayExtra( transition, EndTransition );
		}
	}

	void EndTransition()
	{
		inTransition = false;
		if ( State != Mode.Dormant ) { awakenAfter = false; return; }

		if ( awakenAfter ) { awakenAfter = false; PlayAwakens(); return; }
		if ( wantPose != pose ) ApplyPose();
	}

	void CancelTransition()
	{
		inTransition = false;
		awakenAfter = false;
	}

	void Glow( float level, float seconds )
	{
		if ( !effects.IsValid() ) return;
		if ( seconds <= 0f ) effects.Set( level );
		else effects.Fade( level, seconds );
	}

	void SetWalkAnimation( string name )
	{
		if ( animator.HasAnimation( name ) ) animator.WalkSequence = name;
	}

	string FindClip( params string[] keywords )
	{
		foreach ( var key in keywords )
		{
			var hit = animator.SpeedNames.FirstOrDefault( n => n.Contains( key, StringComparison.OrdinalIgnoreCase ) );
			if ( hit != null ) return hit;
		}
		return null;
	}

	/// <summary>Which takes of agentbark_robothead_* belong to each stage (sorted by ear against the game).</summary>
	static string StageBarks( string voice )
	{
		const string Bank = "bank:NPC_Creatures_Vocalisations/";
		const string S = "agentbark_robothead_stage";

		return voice switch
		{
			"stage1" => Bank + $"{S}01_",
			"stage2" => Bank + $"{S}03_001_|{S}03_003_|{S}03_004_|{S}03_005_|{S}03_006_|{S}03_007_|{S}03_008_|{S}03_009_",
			"stage3" => Bank + $"{S}03_010_",
			_ => null,
		};
	}

	void Scream( string voice, float quietFor, int prio )
	{
		if ( sinceScream <= quietFor ) return;
		sinceScream = 0;
		if ( !bark.IsValid() ) return;

		// The stage barks come straight from the general bank; the rest are project events.
		bark.PlayVoice( StageBarks( voice ) ?? $"NPC_Creatures/Vocalisations/InWorld/Robothead/{voice}", prio );
	}

	void SetVisible( bool visible )
	{
		if ( animator.IsValid() && animator.Renderer.IsValid() ) animator.Renderer.Enabled = visible;
	}

	/// <summary>False while she has vanished.</summary>
	internal bool Shown => !animator.IsValid() || !animator.Renderer.IsValid() || animator.Renderer.Enabled;

	/// <summary>Is she on screen (roughly) with nothing in the way.</summary>
	internal bool PlayerCanSeeMe()
	{

		var camera = Scene.Camera;
		if ( !camera.IsValid() ) return false;

		var chest = WorldPosition + Vector3.Up * 50f;
		var to = chest - camera.WorldPosition;
		if ( Vector3.Dot( camera.WorldRotation.Forward, to.Normal ) < 0.6f ) return false;
		return SomaPlayers.LineOfSight( Scene, GameObject, camera.WorldPosition, chest );
	}

	void Die()
	{
		if ( animator.IsValid() ) animator.Enabled = false;
		if ( head.IsValid() ) head.Enabled = false;
		if ( agent.IsValid() ) agent.Enabled = false;
		SetVisible( true );
		Enabled = false;
	}

	static float Approach( float value, float goal, float step ) =>
		value < goal ? MathF.Min( value + step, goal ) : MathF.Max( value - step, goal );
}
