using System;

namespace Soma;

/// <summary>
/// The Proxy, and its variant Akers (agent_puppet.hps). It hunts by ear more than by eye: noise brings it, running
/// near it or blundering into it starts a hunt, and it charges at where it last sensed you, so stopping or sneaking
/// loses it. When it gives up it wanders off and vanishes for a while.
/// </summary>
public sealed class SomaPuppet : SomaBrain
{
	public enum Mode { Wander, Hidden, Investigate, Listen, Search, Hunt, Pause }

	const int SlowWalk = 0, Walk = 1, FastWalk = 2, SlowRun = 3, Run = 4;
	const string Foley = "NPC_Creatures/Foley/InWorld/CoralPuppet_01/";
	const string SearchExtra = "NPC_Creatures/Vocalisations/InWorld/Puppet/search_extra";

	[Property] public bool IsAkers { get; set; }

	/// <summary>Turn off to keep it from disappearing.</summary>
	[Property] public bool CanHide { get; set; } = true;

	/// <summary>Seconds it stays gone (the script waits 100 to 140).</summary>
	[Property] public float HideMin { get; set; } = 20f;
	[Property] public float HideMax { get; set; } = 45f;

	public override float[] Speeds => new[]
	{
		0.6f * M * WalkSpeedMul, (IsAkers ? 0.9f : 0.7f) * M * WalkSpeedMul, (IsAkers ? 2.25f : 1.5f) * M * WalkSpeedMul,
		3.4f * M * RunSpeedMul, 6.3f * M * RunSpeedMul,
	};
	public override (float, float) Gait => (3.2f, 3f);
	protected override string SoundSetName => "Puppet";
	protected override (float, float, float, float) Ears => (7f, 16f, 18f, 60f);

	/// <summary>It has spells of sharper hearing, more so while searching.</summary>
	protected override float EarMultiplier =>
		State == Mode.Search ? 1.35f + sensitivity * 0.35f : sharp ? (IsAkers ? 1.65f : 1.25f) : 1f;

	public Mode State { get; private set; }

	TimeUntil timer, nextMove, nextSpeed, nextCheck, nextLeaveCheck, nextPounce, nextAwareness, windUp, sensing, ambientNoise, pauseOver, searchOver;
	float searchAround, runCount, sensitivity, hearCount;
	bool walking, goingHome, sharp, ending, afterHit, hideNext;
	int outOfSight, steps, soundPriority;
	Vector3 soundPosition;

	protected override void Begin() => Enter( Mode.Wander );

	void Enter( Mode mode, float seconds = 0f )
	{
		if ( mode == Mode.Hunt && !recovered ) mode = Mode.Search;
		var previous = State;
		Changed( State, mode );
		State = mode;
		if ( previous == Mode.Hidden && mode != Mode.Hidden ) Hide( false );
		SetSearchAnimations( mode == Mode.Search );
		Senses( 360f, 1f );

		switch ( mode )
		{
			case Mode.Wander:
				Speed( Walk );
				searchAround = Game.Random.Float( 15f, 20f );
				goingHome = false;
				walking = false;
				nextMove = Game.Random.Float( 0.5f, 2f );
				Bark( sounds.Idle );
				break;

			case Mode.Hidden:
				Stop();
				Hide( true );
				Bark( default );
				timer = Game.Random.Float( HideMin, HideMax );
				ambientNoise = Game.Random.Float( 6f, 15f );
				steps = 0;
				break;

			case Mode.Investigate:
				Speed( Walk );
				React();
				Bark( sounds.Idle );
				break;

			case Mode.Listen:
				Stop();
				Speed( Walk );
				timer = Game.Random.Float( 5f, 9f );
				Bark( sounds.Search );
				break;

			case Mode.Search:
				Stop();
				Speed( Walk );
				Say( sounds.InvestigateOver, 2, 3f ); // search_start
				Bark( sounds.Search );
				Alarm();
				soundPriority = 0;
				sensitivity = 0f;
				walking = false;
				searchOver = Game.Random.Float( 20f, 30f );
				pauseOver = 2f;
				nextMove = Game.Random.Float( 2f, 10f );
				break;

			case Mode.Hunt:
				Say( sounds.Spot, 4, 2f );
				Bark( sounds.Hunt );
				Stop();
				Face( target.Feet );
				Speed( Run );
				windUp = previous is Mode.Wander or Mode.Hidden ? 2.75f : 1.75f;
				lastKnown = target.Feet;
				sensing = 0f;
				ending = false;
				break;

			case Mode.Pause:
				Stop();
				Bark( default );
				timer = seconds > 0f ? seconds : Game.Random.Float( 2f, 5f );
				break;
		}
	}

	void SetSearchAnimations( bool searching )
	{
		var walk = searching ? "walk_search" : "walk";
		var idle = searching ? "idle_search" : "idle";
		if ( animator.HasAnimation( walk ) ) animator.WalkSequence = walk;
		if ( animator.HasAnimation( idle ) ) animator.IdleSequence = idle;
	}

	/// <summary>Something made a noise: cry out, stop, then go there.</summary>
	void React()
	{
		Say( sounds.Hears, 2, 1f );
		Stop();
		walking = false;
		hearCount = 0f;
		PlayClip( "hears_player", "hear_player" );
		timer = IsAkers ? 2.3f : 3f;
		if ( (soundPosition - target.Feet).Length < 3.5f * M && (distance < 7f || watched) ) Alarm();
	}

	protected override void Think( float delta )
	{
		UpdateAwareness();
		if ( State is not (Mode.Hidden or Mode.Hunt or Mode.Pause) && recovered ) CheckHunt();

		switch ( State )
		{
			case Mode.Wander: Wander( delta ); break;
			case Mode.Hidden: WaitHidden(); break;
			case Mode.Investigate: Investigate( delta ); break;

			case Mode.Listen:
				Face( soundPosition );
				if ( timer ) Enter( Mode.Wander );
				break;

			case Mode.Search: Search( delta ); break;
			case Mode.Hunt: Hunt(); break;

			case Mode.Pause:
				if ( !timer ) break;
				if ( hideNext && CanHide ) { hideNext = false; Enter( Mode.Hidden ); }
				else if ( afterHit && (playerSpeed > 2.5f || detected) ) { afterHit = false; Enter( Mode.Hunt ); }
				else { afterHit = hideNext = false; Enter( Mode.Search ); }
				break;
		}
	}

	void UpdateAwareness()
	{
		if ( !nextAwareness ) return;
		sharp = !sharp;
		nextAwareness = sharp ? Game.Random.Float( 1f, 4f ) : Game.Random.Float( 10f, 15f );
	}

	/// <summary>Coming too close sets it off, from further away the faster you are and if you're in front of it.</summary>
	void CheckHunt()
	{
		if ( !nextCheck || !hasTarget ) return;
		nextCheck = 0.1f;

		var hard = IsAkers && knockdowns == 0;
		var easy = IsAkers ? knockdowns > 2 || playerHealth < 0.3f : knockdowns > 1 || playerHealth < 0.5f;
		var reach = 1.55f;
		if ( !easy && AngleTo( target.Feet ) < 80f )
		{
			if ( playerSpeed > 3.5f ) reach *= hard ? 6f : 3.25f;
			else if ( playerSpeed > 1.95f ) reach *= 2.25f;
			else if ( playerSpeed > 1.15f ) reach *= 1.75f;
			if ( hard ) reach *= 1.5f;
		}
		else
		{
			if ( playerSpeed > 3.5f ) reach *= hard ? 6f : 2.5f;
			else if ( playerSpeed > 1.5f ) reach *= 1.75f;
		}

		// Akers also loses patience with anyone who keeps sprinting about.
		if ( IsAkers && !easy )
		{
			runCount = playerSpeed > 3.5f && distance < 25f ? runCount + 0.1f : MathF.Max( 0f, runCount - 0.1f );
			if ( runCount > 2.8f ) { runCount = 0f; Enter( Mode.Hunt ); return; }
		}

		var mustMove = playerHealth < 0.5f;
		if ( distance < reach && detected && (!mustMove || playerSpeed > 0.9f) ) Enter( Mode.Hunt );
	}

	void Wander( float delta )
	{
		Speed( distance > 15f && distance < 60f ? FastWalk : Walk );

		if ( walking && searchAround > 0f ) searchAround -= delta;

		if ( goingHome )
		{
			if ( !nextLeaveCheck ) return;
			nextLeaveCheck = 0.2f;
			outOfSight = distance > 15f && !Seen( WorldPosition + Vector3.Up * 50f ) ? outOfSight + 1 : 0;
			if ( outOfSight >= 10 ) Enter( Mode.Hidden );
			else if ( !mover.Moving && sinceState > 1f ) Enter( Mode.Wander );
			return;
		}

		if ( !nextMove ) return;

		// Time to leave: head somewhere well away, and vanish once nobody can see.
		if ( searchAround <= 0f && CanHide )
		{
			var away = (WorldPosition - target.Feet).WithZ( 0 ).Normal * 5f * M;
			if ( RandomPoint( WorldPosition + away, 17f, 27f, out var far ) )
			{
				Go( far );
				goingHome = true;
				outOfSight = 0;
				sinceState = 0f;
				return;
			}
			searchAround = 10f;
		}

		if ( mover.Moving && Game.Random.Int( 0, 2 ) == 0 )
		{
			Stop();
			nextMove = Game.Random.Float( 2f, 6f );
			return;
		}

		var centre = hasTarget && distance < 60f ? target.Feet : home;
		if ( RandomPoint( centre, 5f, 9f, out var point ) ) Go( point );
		walking = true;
		nextMove = Game.Random.Float( 3f, 8f );
	}

	/// <summary>Gone, but still about: distant movement and footsteps, then back out of sight.</summary>
	void WaitHidden()
	{
		if ( ambientNoise && hasTarget )
		{
			var direction = Vector3.Random.WithZ( 0 ).Normal;
			if ( IsAkers && steps == 0 && Game.Random.Int( 0, 1 ) == 0 ) steps = Game.Random.Int( 3, 7 );

			if ( steps > 0 )
			{
				steps--;
				SomaAudio.PlayAt( Foley + "walk_step", target.Feet + direction * Game.Random.Float( 14f, 25f ) * M, range: 30f );
				ambientNoise = Game.Random.Float( 1f, 1.5f );
			}
			else
			{
				SomaAudio.PlayAt( Foley + "distant_events/movement", target.Feet + direction * 20f * M, range: 40f );
				ambientNoise = Game.Random.Float( 13f, 40f );
			}
		}

		if ( !timer ) return;

		var centre = hasTarget ? target.Feet : home;
		for ( var i = 0; i < 4; i++ )
		{
			if ( !RandomPoint( centre, 10f, 22f, out var point ) || Seen( point + Vector3.Up * 50f ) ) continue;
			Relocate( point );
			Enter( Mode.Wander );
			return;
		}
		timer = 3f;
	}

	void Investigate( float delta )
	{
		hearCount = MathF.Max( 0f, hearCount - delta * 0.25f );
		if ( distance < (playerHealth > 0.7f ? 1.5f : 3f) ) { Enter( Mode.Listen ); return; }

		if ( !walking )
		{
			Face( soundPosition );
			if ( !timer ) return;
			walking = true;
			Go( soundPosition );
			timer = 25f;
			return;
		}

		if ( nextSpeed )
		{
			nextSpeed = 0.3f;
			var toGoal = FlatDistance( soundPosition );
			if ( IsAkers ) Speed( distance > 10f && toGoal > 5f ? FastWalk : Walk );
			else if ( toGoal > 16f && distance > 7f ) Speed( Run );
			else if ( toGoal > 10f && distance > 5.5f ) Speed( SlowRun );
			else if ( toGoal > 5f && distance > 4.5f ) Speed( FastWalk );
			else Speed( Walk );
		}

		if ( !mover.Moving || timer ) Enter( Mode.Listen );
	}

	void Search( float delta )
	{
		sensitivity = MathF.Max( 0f, sensitivity - delta * 0.35f );
		Alarm();
		Speed( distance > 10f || (!IsAkers && distance > 5f) ? FastWalk : Walk );

		if ( searchOver ) { Enter( Mode.Wander ); return; }

		if ( nextPounce && detected && recovered )
		{
			nextPounce = 1f;
			var mustMove = playerHealth < 0.465f;
			if ( (!mustMove || playerSpeed > 0.9f) &&
				(distance < 2f || (distance < 9f && playerSpeed > 1.95f) || (distance < 16f && playerSpeed > 3.8f) ||
				 (distance < 5.5f && playerSpeed > 1.6f) || (distance < 4f && playerSpeed > 1.1f)) )
			{
				Enter( Mode.Hunt );
				return;
			}
		}

		if ( !nextMove ) return;

		if ( walking )
		{
			Stop();
			walking = false;
			nextMove = IsAkers ? Game.Random.Float( 2f, 10f ) : Game.Random.Float( 2f, 5f );
		}
		else
		{
			if ( RandomPoint( target.Feet, 5f, MathF.Max( MathF.Min( distance * 0.5f, 20f ), 7f ), out var point ) ) Go( point );
			walking = true;
			nextMove = Game.Random.Float( 2f, 5f );
		}
	}

	void Hunt()
	{
		if ( !windUp ) { Face( target.Feet ); return; }
		if ( Attack() ) return;

		// It only knows where you are while you're close, or loud.
		if ( (detected && ((distance < 10f && playerSpeed > 2.1f) || distance < 5.2f)) || (playerSpeed > 3.5f && distance < 15f) )
			sensing = 1.5f;
		if ( !sensing ) lastKnown = target.Feet;

		if ( !ending )
		{
			Speed( Run );
			Chase( lastKnown );
			if ( sinceState < 3.2f || (mover.Moving && FlatDistance( lastKnown ) > 1.2f) ) return;
			ending = true;
			timer = 1f;
			return;
		}

		if ( !sensing ) { ending = false; return; }
		if ( !timer ) return;
		Say( sounds.Lose, 3, 3f );
		Enter( Mode.Pause, Game.Random.Float( 2f, 5f ) );
	}

	protected override void Heard( Vector3 position, int priority )
	{
		switch ( State )
		{
			case Mode.Wander:
				soundPosition = position;
				soundPriority = priority;
				Enter( Mode.Investigate );
				break;

			case Mode.Hidden:
				// Only gunfire brings it out early.
				if ( priority < 5 ) return;
				if ( !RandomPoint( position, 6f, 14f, out var point ) ) return;
				Relocate( point );
				soundPosition = position;
				soundPriority = priority;
				Enter( Mode.Investigate );
				break;

			case Mode.Investigate:
				var closer = FlatDistance( position ) < FlatDistance( soundPosition ) - 1.5f;
				if ( priority <= soundPriority && !closer ) return;
				soundPosition = position;
				soundPriority = priority;
				var count = hearCount + (distance < 10f && detected && recovered ? 1f : 0f);
				if ( walking ) React();
				hearCount = count;
				if ( hearCount > 2f ) Enter( Mode.Search );
				break;

			case Mode.Listen:
				if ( (position - target.Feet).Length > 10f * M || distance > 10f || !detected ) return;
				soundPosition = position;
				Face( position );
				Enter( Mode.Search );
				break;

			case Mode.Search:
				if ( !pauseOver ) return;
				soundPosition = position;
				sensitivity = MathF.Min( 3f, sensitivity + 1f );
				Go( position );
				walking = true;
				nextMove = 4f;
				searchOver = Game.Random.Float( 10f, 20f );
				Say( SearchExtra, 2, 3f );
				break;
		}
	}

	protected override void Provoked()
	{
		if ( State != Mode.Hunt ) Enter( Mode.Hunt );
	}

	protected override void Hit( bool fatal )
	{
		afterHit = !fatal;
		hideNext = fatal;
		Enter( Mode.Pause, fatal ? 4f : Game.Random.Float( 2f, 4f ) );
		if ( !fatal ) return;
		PlayClip( "pick_up_player" );
		if ( sounds.Kill != null ) SomaAudio.Play2D( sounds.Kill );
	}

	protected override (string, float, int) Music()
	{
		if ( State == Mode.Hunt ) return (sounds.HuntMusic, sounds.HuntVolume, SomaMusic.Hunt);
		if ( State == Mode.Hidden ) return (null, 0f, SomaMusic.Ambient);
		if ( Alarmed ) return (IsAkers ? "NPC_generic_darkencounter1" : sounds.AlertMusic, sounds.AlertVolume, SomaMusic.Alert);
		var on = Ambience( State == Mode.Wander, 7.5f, 12f, 18.5f );
		return (on ? (IsAkers ? "NPC_generic_darkencounter5" : sounds.AmbientMusic) : null, sounds.AmbientVolume, SomaMusic.Ambient);
	}
}
