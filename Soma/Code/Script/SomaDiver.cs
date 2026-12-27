using System;

namespace Soma;

/// <summary>
/// The diving suit (agent_deepsea_suit.hps). It drifts around the player, and once it has noticed them it only comes
/// on while they look away: watch it and it stops, keep watching and it eventually walks anyway. Get within touching
/// distance, or stand still near it, and it charges.
/// </summary>
public sealed class SomaDiver : SomaBrain
{
	public enum Mode { Wander, Spotted, Stalk, Investigate, Hunt, Feed }

	const int Walk = 0, FastWalk = 1, Jog = 2, Run = 3;

	public override float[] Speeds => new[] { 0.6f * M * WalkSpeedMul, 1.9f * M * WalkSpeedMul, 3.2f * M * RunSpeedMul, 5.8f * M * RunSpeedMul };
	public override (float, float) Gait => (3.9f, 3.7f);
	protected override string SoundSetName => "DeepseaSuit";
	protected override (float, float, float, float) Ears => (5f, 12f, 14f, 50f);
	protected override string[] AttackClips => ["attack", "grab"];

	public Mode State { get; private set; }

	TimeUntil timer, nextMove, goHunt, nextBuildUp, windUp, lostTimer;
	float creepCount, buildUp;
	bool creeping, pausing, walking, looking, lost;
	Vector3 soundPosition;
	int soundPriority;

	protected override void Begin() => Enter( Mode.Wander );

	void Enter( Mode mode )
	{
		if ( mode == Mode.Hunt && !recovered ) mode = Mode.Wander;
		Changed( State, mode );
		State = mode;

		switch ( mode )
		{
			case Mode.Wander:
				Senses( 160f, 1f );
				Speed( Walk );
				Stop();
				pausing = true;
				nextMove = Game.Random.Float( 0.5f, 2f );
				Bark( sounds.Idle );
				break;

			case Mode.Spotted:
				Senses( 360f, 1.3f );
				Stop();
				Speed( Walk );
				Alarm();
				timer = Game.Random.Float( 1f, 3f );
				nextMove = 0.25f;
				Bark( default );
				break;

			case Mode.Stalk:
				Senses( 360f, 1.3f );
				agent.RevealPlayerPos();
				lastKnown = target.Feet;
				Speed( Walk );
				creeping = false;
				creepCount = 0f;
				goHunt = Game.Random.Float( 3f, 5f ) * (playerHealth <= 0.55f ? 2f : 1f);
				Say( sounds.StartHunt, 3 );
				Alarm();
				Bark( default );
				break;

			case Mode.Investigate:
				Senses( 160f, 1.3f );
				Speed( Walk );
				Listen();
				Bark( sounds.Search );
				break;

			case Mode.Hunt:
				Senses( 336f, 2f );
				Stop();
				Face( target.Feet );
				windUp = 1.2f;
				lost = false;
				Say( sounds.StartHunt, 4 );
				Bark( sounds.Hunt );
				break;

			case Mode.Feed:
				Stop();
				Bark( default );
				timer = 5f;
				break;
		}
	}

	/// <summary>Stop, react, and only then walk over.</summary>
	void Listen()
	{
		Stop();
		walking = looking = false;
		PlayClip( "hear_player", "hears_player" );
		Say( sounds.Hears, 2, 2f );
		if ( (soundPosition - target.Feet).Length < 3.5f * M ) Alarm();
		timer = 3.25f;
	}

	protected override void Think( float delta )
	{
		if ( State is not (Mode.Hunt or Mode.Feed) && recovered ) BuildUp();

		switch ( State )
		{
			case Mode.Wander: Wander(); break;

			case Mode.Spotted:
				// It turns to you in an instant, but only while you aren't looking.
				if ( !watched && nextMove )
				{
					nextMove = 0.15f;
					if ( AngleTo( target.Feet ) > 15f ) mover.TurnInstantlyToPos( target.Feet );
				}
				if ( timer ) Enter( Mode.Stalk );
				break;

			case Mode.Stalk: Stalk( delta ); break;
			case Mode.Investigate: Investigate(); break;
			case Mode.Hunt: Hunt(); break;

			case Mode.Feed:
				if ( timer ) Enter( Mode.Wander );
				break;
		}
	}

	/// <summary>Standing still right next to it is not safe.</summary>
	void BuildUp()
	{
		if ( !nextBuildUp ) return;
		nextBuildUp = 0.2f;

		var mul = distance < 1.8f ? 1f : distance < 3.2f ? 0.25f : distance < 4.9f ? 0.05f : 0f;
		if ( detected && mul > 0f && (playerSpeed < 0.5f || distance < 1.5f) ) buildUp = MathF.Min( 2f, buildUp + 0.2f * mul );
		else buildUp = MathF.Max( 0f, buildUp - 0.2f );

		if ( buildUp < 1.9f ) return;
		buildUp = 0f;
		Enter( Mode.Hunt );
	}

	void Wander()
	{
		if ( detected && recovered ) { Enter( Mode.Spotted ); return; }

		Speed( distance < 10f || watched ? Walk : distance < 16f ? FastWalk : Jog );

		if ( !pausing )
		{
			if ( mover.Moving && !nextMove ) return;
			Stop();
			pausing = true;
			nextMove = Game.Random.Float( 1f, 5f );
			return;
		}

		if ( !nextMove ) return;

		// Somewhere around the player when they are about, otherwise around where it started.
		var centre = hasTarget && distance < 60f ? target.Feet : home;
		var min = Game.Random.Float( 5f, 10f );
		var extra = Game.Random.Int( 0, 2 ) == 0 ? 10f : 0f;
		if ( RandomPoint( centre, min, min + Game.Random.Float( 5f, 10f ) + extra, out var point ) ) Go( point );
		pausing = false;
		nextMove = 20f;
	}

	void Stalk( float delta )
	{
		Alarm();

		// Frozen while watched, until its patience runs out; then it moves anyway for a few seconds.
		if ( !watched ) { creeping = false; creepCount = 0f; }
		else if ( !creeping )
		{
			if ( creepCount <= 0f ) creepCount = Game.Random.Float( 1f, 3f );
			creepCount -= delta * (playerSpeed < 0.5f ? 0.3f : 1f);
			if ( creepCount <= 0f ) { creeping = true; creepCount = 0f; }
		}
		else
		{
			if ( creepCount <= 0f ) creepCount = Game.Random.Int( 0, 2 ) == 0 ? Game.Random.Float( 3f, 7f ) : Game.Random.Float( 1f, 3f );
			creepCount -= delta;
			if ( creepCount <= 0f ) { creeping = false; creepCount = Game.Random.Float( 3f, 7f ); }
		}

		Speed( distance > 6f ? Jog : distance > 4f || !detected ? FastWalk : Walk );

		if ( distance < 1.75f && detected && recovered && (!watched || goHunt) ) { Enter( Mode.Hunt ); return; }
		if ( goHunt ) goHunt = Game.Random.Float( 1f, 2f );

		if ( watched && (!creeping || distance < 5.25f) )
		{
			Stop();
			if ( creeping ) { creeping = false; creepCount = 0f; }
			return;
		}

		if ( detected ) Chase( target.Feet );
		else if ( FlatDistance( lastKnown ) > 2.5f && (sinceState < 1f || mover.Moving) ) Chase( lastKnown );
		else Enter( Mode.Wander );
	}

	void Investigate()
	{
		if ( detected && recovered ) { Enter( Mode.Spotted ); return; }

		Speed( distance < 7f ? Walk : distance < 16f ? FastWalk : Jog );

		if ( looking )
		{
			Face( soundPosition );
			if ( timer ) Enter( Mode.Wander );
			return;
		}

		if ( !walking )
		{
			Face( soundPosition );
			if ( !timer ) return;
			walking = true;
			Go( soundPosition );
			timer = 20f;
			return;
		}

		if ( mover.Moving && !timer ) return;
		Stop();
		looking = true;
		timer = Game.Random.Float( 2f, 3f );
		Say( sounds.InvestigateOver, 1 );
	}

	void Hunt()
	{
		if ( !windUp ) { Face( target.Feet ); return; }
		Speed( Run );
		if ( Attack() ) return;

		if ( detected ) { lost = false; Chase( target.Feet ); return; }

		if ( FlatDistance( lastKnown ) > 1.5f && mover.Moving ) return;
		if ( !lost ) { lost = true; lostTimer = 1.5f; }
		else if ( lostTimer ) Enter( Mode.Wander );
	}

	protected override void Heard( Vector3 position, int priority )
	{
		if ( State == Mode.Wander )
		{
			soundPosition = position;
			soundPriority = priority;
			Enter( Mode.Investigate );
		}
		else if ( State == Mode.Investigate && priority > soundPriority )
		{
			soundPosition = position;
			soundPriority = priority;
			Listen();
		}
	}

	protected override void Provoked()
	{
		if ( State != Mode.Hunt ) Enter( Mode.Hunt );
	}

	protected override void Hit( bool fatal )
	{
		Enter( Mode.Feed );
		if ( !fatal ) return;
		PlayClip( "eats_player" );
		if ( sounds.Kill != null ) SomaAudio.Play2D( sounds.Kill );
	}

	protected override (string, float, int) Music()
	{
		if ( State == Mode.Hunt ) return (sounds.HuntMusic, sounds.HuntVolume, SomaMusic.Hunt);
		if ( Alarmed ) return (sounds.AlertMusic, sounds.AlertVolume, SomaMusic.Alert);
		var track = Ambience( State == Mode.Wander, 7.5f, 12f, 18.5f ) ? sounds.AmbientMusic : null;
		return (track, sounds.AmbientVolume, SomaMusic.Ambient);
	}
}
