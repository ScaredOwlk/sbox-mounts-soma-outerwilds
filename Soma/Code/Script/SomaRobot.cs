using System;

namespace Soma;

/// <summary>
/// The infected construct (agent_infected_robot.hps). Narrow eyed. When it spots you it stops and watches; stay put
/// and it only stares for a while, walk off and it follows, run and it hunts.
/// </summary>
public sealed class SomaRobot : SomaBrain
{
	public enum Mode { Wander, Watch, Aggressive, Investigate, Search, Hunt, Wait }

	const int Walk = 0, FastWalk = 1, Investigating = 2, Run = 3;

	public override float[] Speeds => new[] { 0.8f * M * WalkSpeedMul, 1.6f * M * WalkSpeedMul, 1.2f * M * WalkSpeedMul, 4.2f * M * RunSpeedMul };
	public override (float, float) Gait => (2f, 1.9f);
	protected override string SoundSetName => "InfectedRobot";
	protected override (float, float, float, float) Ears => (3.2f, 8f, 10f, 50f);

	public Mode State { get; private set; }

	SomaNpcLights lights;
	TimeUntil timer, nextMove, goAggressive, actionCheck, cannotStop, goHunt, windUp, lostTimer;
	float startDistance;
	int walkCount;
	bool following, walking, looking, lost;
	Vector3 soundPosition;
	int soundPriority;
	Mode afterWait;

	protected override void Begin() => Enter( Mode.Wander );

	void Enter( Mode mode, float seconds = 0f )
	{
		if ( mode == Mode.Hunt && !recovered ) mode = Mode.Wander;
		var previous = State;
		Changed( State, mode );
		State = mode;

		switch ( mode )
		{
			case Mode.Wander:
				Senses( 80f, 1f );
				Speed( Walk );
				nextMove = Game.Random.Float( 0.3f, 3f );
				Bark( sounds.Idle );
				break;

			case Mode.Watch:
				Senses( 320f, 5f );
				Stop();
				Speed( Walk );
				if ( previous != Mode.Hunt ) Say( sounds.Spot, 3 );
				var wary = playerHealth <= 0.55f ? 2f : 1f;
				goAggressive = previous == Mode.Search ? Game.Random.Float( 2f, 4f ) * wary : Game.Random.Float( 5f * wary, 15f );
				following = false;
				walkCount = 0;
				startDistance = distance;
				actionCheck = 1f;
				Face( target.Feet );
				Bark( default );
				break;

			case Mode.Aggressive:
				Senses( 168f, 5f );
				agent.RevealPlayerPos();
				lastKnown = target.Feet;
				Speed( FastWalk );
				Go( lastKnown );
				goHunt = Game.Random.Float( 3f, 5f ) * (playerHealth <= 0.55f ? 2f : 1f);
				Say( sounds.StartHunt, 3 );
				Bark( sounds.Hunt );
				break;

			case Mode.Investigate:
				Senses( 120f, 2f );
				Speed( Investigating );
				Listen();
				Bark( sounds.Search );
				break;

			case Mode.Search:
				Senses( 120f, 1.5f );
				Speed( FastWalk );
				Go( lastKnown );
				walking = true;
				Bark( sounds.Search );
				break;

			case Mode.Hunt:
				Senses( 168f, 2f );
				Stop();
				Face( target.Feet );
				windUp = distance < 2f ? 0.7f : 0.1f;
				lost = false;
				Say( sounds.StartHunt, 4 );
				Bark( sounds.Hunt );
				break;

			case Mode.Wait:
				Stop();
				agent.ResetPlayerDetectionState();
				detected = false;
				timer = seconds;
				Bark( default );
				break;
		}
	}

	void Listen()
	{
		Stop();
		walking = looking = false;
		PlayClip( "hears_player", "hear_player" );
		Say( sounds.Hears, 2 );
		timer = 3.5f;
	}

	protected override void Think( float delta )
	{
		if ( head.IsValid() ) head.Tracking = State == Mode.Watch;

		// The head lamp: brighter once the player is noticed, fading back after (agent_infected_robot.hps OnUpdate).
		if ( !lights.IsValid() ) lights = GetComponent<SomaNpcLights>();
		if ( lights.IsValid() ) lights.Notice( State is Mode.Watch or Mode.Aggressive or Mode.Hunt, delta );

		switch ( State )
		{
			case Mode.Wander:
				if ( detected && recovered ) { Enter( Mode.Watch ); break; }
				Speed( distance > 7f && mover.Moving && FlatDistance( mover.Goal ) > 12f ? FastWalk : Walk );
				if ( mover.Moving || !nextMove ) break;
				if ( RandomPoint( home, 3f, 18f, out var point ) ) Go( point );
				nextMove = Game.Random.Float( 4f, 10f );
				break;

			case Mode.Watch: Watch(); break;
			case Mode.Aggressive: Aggressive(); break;
			case Mode.Investigate: Investigate(); break;

			case Mode.Search:
				if ( detected && recovered ) { Enter( Mode.Watch ); break; }
				if ( walking )
				{
					if ( sinceState < 1f || mover.Moving ) break;
					walking = false;
					timer = Game.Random.Float( 2f, 5f );
				}
				else if ( timer ) Enter( Mode.Wander );
				break;

			case Mode.Hunt: Hunt(); break;

			case Mode.Wait:
				if ( timer ) Enter( afterWait );
				break;
		}
	}

	void Watch()
	{
		if ( !detected ) { Enter( Mode.Search ); return; }

		if ( !following && AngleTo( target.Feet ) > 55f ) Face( target.Feet );
		if ( following )
		{
			Chase( target.Feet );
			if ( !mover.Moving && sinceState > 1f && distance < 2f ) following = false;
		}

		if ( goAggressive ) { Enter( Mode.Aggressive ); return; }
		if ( !actionCheck ) return;
		actionCheck = 1f;

		if ( distance < 2.7f && recovered ) { Enter( Mode.Hunt ); return; }

		if ( !following && playerSpeed > 1f && distance > startDistance + 1f && recovered )
		{
			// You're leaving: it comes too.
			startDistance += 1f;
			following = true;
			cannotStop = Game.Random.Float( 1f, 3f );
		}

		if ( following && playerSpeed < 0.2f && cannotStop )
		{
			walkCount = 0;
			Stop();
			following = false;
		}

		if ( !following || !recovered ) return;
		walkCount++;
		if ( (playerSpeed > 3f || walkCount > 6) && playerHealth > 0.55f ) Enter( Mode.Hunt );
	}

	void Aggressive()
	{
		if ( detected && distance < 3.5f && recovered ) { Enter( Mode.Hunt ); return; }

		if ( goHunt )
		{
			goHunt = Game.Random.Float( 1f, 2f );
			if ( detected && recovered ) { Enter( Mode.Hunt ); return; }
		}

		if ( detected ) Chase( target.Feet );
		else if ( sinceState > 1f && !mover.Moving ) Enter( Mode.Search );
	}

	void Investigate()
	{
		if ( detected && recovered ) { Enter( Mode.Watch ); return; }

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
			timer = 25f;
			return;
		}

		Speed( distance < 10f ? Investigating : distance < 16f ? FastWalk : Run );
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

		if ( mover.Moving && FlatDistance( lastKnown ) > 1.5f ) return;
		if ( !lost ) { lost = true; lostTimer = 1.5f; }
		else if ( lostTimer ) Enter( Mode.Search );
	}

	protected override void Heard( Vector3 position, int priority )
	{
		switch ( State )
		{
			case Mode.Search:
				// It already knows about noise from where you were.
				if ( (position - lastKnown).Length < 2f * M ) return;
				goto case Mode.Wander;

			case Mode.Wander:
				soundPosition = position;
				soundPriority = priority;
				Enter( Mode.Investigate );
				break;

			case Mode.Investigate:
				if ( priority <= soundPriority ) return;
				soundPosition = position;
				soundPriority = priority;
				Listen();
				break;
		}
	}

	protected override void Provoked()
	{
		if ( State != Mode.Hunt ) Enter( Mode.Hunt );
	}

	protected override void Hit( bool fatal )
	{
		afterWait = fatal ? Mode.Wander : Mode.Aggressive;
		Enter( Mode.Wait, fatal ? 7.5f : 1.25f );
	}

	protected override (string, float, int) Music()
	{
		if ( State == Mode.Hunt ) return (sounds.HuntMusic, sounds.HuntVolume, SomaMusic.Hunt);
		if ( State is Mode.Watch or Mode.Aggressive or Mode.Search ) return (sounds.AlertMusic, sounds.AlertVolume, SomaMusic.Alert);
		var on = Ambience( true, 12f, 12f, 20f );
		return (on ? sounds.AmbientMusic : null, sounds.AmbientVolume, SomaMusic.Ambient);
	}
}
