namespace OverlordMount;

public enum Team { Horde, Hostile, Friendly }

public record Stats( float Health, float Speed, float Height, float Damage, float Cooldown, Color Tint )
{
	public static Stats For( Role role ) => role switch
	{
		Role.MinionRed => new( 40, 190, 42, 12, 1.6f, Color.Red ),
		Role.MinionGreen => new( 70, 220, 42, 9, 0.8f, Color.Green ),
		Role.MinionBlue => new( 60, 210, 40, 6, 1.2f, Color.Blue ),
		Role.MinionBrown => new( 120, 200, 46, 15, 1.0f, new Color( 0.45f, 0.28f, 0.14f ) ),
		Role.Overlord => new( 800, 140, 96, 40, 1.4f, new Color( 0.3f, 0.3f, 0.35f ) ),
		Role.Friendly => new( 60, 90, 70, 0, 1, Color.Yellow ),
		_ => new( 150, 130, 72, 14, 1.3f, new Color( 0.8f, 0.5f, 0.3f ) )
	};
}

/// <summary>Anything alive: health, movement, animation, drowning.</summary>
public abstract class Creature : Component, Component.IDamageable
{
	[Property] public Role Role { get; set; }
	[Property] public Team Team { get; set; }
	[Property, Sync] public float Health { get; set; } = 100;
	[Property] public float MaxHealth { get; set; } = 100;
	[Property] public float Speed { get; set; } = 150;
	[Property] public float Height { get; set; } = 64;
	[Property] public float Damage { get; set; } = 10;
	[Property] public float Cooldown { get; set; } = 1;
	[Property] public bool CanSwim { get; set; }
	/// <summary>Whoever commands this creature.</summary>
	[Property] public GameObject Master { get; set; }

	public bool Dead { get; private set; }
	public float ShieldUntil;
	protected NavMeshAgent Agent => GetComponent<NavMeshAgent>( true );
	public float HasteUntil;
	SkinnedModelRenderer Body => GetComponentInChildren<SkinnedModelRenderer>();

	TimeUntil attackReady;
	TimeUntil actionDone;
	TimeSince deadFor;
	float underwater;
	Motion? playing;

	public void Setup( Role role, Stats stats )
	{
		Role = role;
		Health = MaxHealth = stats.Health;
		Speed = stats.Speed;
		Height = stats.Height;
		Damage = stats.Damage;
		Cooldown = stats.Cooldown;
		CanSwim = role is not (Role.MinionBrown or Role.MinionRed or Role.MinionGreen);
		Team = role switch
		{
			Role.MinionBrown or Role.MinionRed or Role.MinionGreen or Role.MinionBlue or Role.Overlord => Team.Horde,
			Role.Friendly => Team.Friendly,
			_ => Team.Hostile
		};
	}

	protected override void OnUpdate()
	{
		if ( IsProxy ) return;
		if ( Dead )
		{
			if ( deadFor > CorpseTime ) GameObject.Destroy();
			return;
		}
		if ( Drown() ) return;
		Think();
		if ( actionDone )
		{
			var moving = Agent is { } agent && agent.Velocity.WithZ( 0 ).Length > 15;
			Loop( underwater > 0 ? Motion.Swim : moving ? Motion.Run : Motion.Idle );
		}
	}

	protected abstract void Think();
	protected virtual float CorpseTime => 6;

	bool Drown()
	{
		var head = WorldPosition + Vector3.Up * Height * 0.75f;
		bool wet = DeepWater.Contains( Scene, head ) || Scene.GetAll<WaterBody>().Any( w => w.Contains( head ) );
		underwater = wet ? underwater + Time.Delta : 0;
		if ( !wet || CanSwim || underwater < 3 ) return false;
		Health = 0;
		Die( Motion.Drown );
		return true;
	}

	public virtual void OnDamage( in DamageInfo damage )
	{
		if ( Dead || IsProxy ) return;
		Health -= damage.Damage * (Time.Now < ShieldUntil ? 0.3f : 1);
		if ( Health <= 0 ) Die( Motion.Death );
		else OnHurt( damage.Attacker );
	}

	protected virtual void OnHurt( GameObject attacker ) { }

	protected virtual void Die( Motion motion )
	{
		Dead = true;
		Health = 0;
		deadFor = 0;
		Agent?.Stop();
		if ( Agent is { } agent ) agent.Enabled = false;
		if ( !Play( motion, false ) && !Play( Motion.Death, false ) )
			WorldRotation *= Rotation.FromRoll( 90 ); // no death clip: just fall over
	}

	public virtual void Revive( float health )
	{
		if ( !Dead ) return;
		Dead = false;
		Health = health;
		underwater = 0;
		WorldRotation = Rotation.FromYaw( WorldRotation.Yaw() );
		if ( Agent is { } agent )
		{
			agent.Enabled = true;
			agent.SetAgentPosition( WorldPosition );
		}
		playing = null;
		actionDone = 0;
	}

	public void Heal( float amount )
	{
		if ( !Dead ) Health = MathF.Min( Health + amount, MaxHealth );
	}

	// ---- movement ----

	public void MoveTo( Vector3 target, float arrive = 16 )
	{
		if ( Agent is not { Enabled: true } agent ) return;
		if ( Flat( target - WorldPosition ) <= arrive )
		{
			agent.Stop();
			return;
		}
		agent.MaxSpeed = Speed * (Time.Now < HasteUntil ? 1.3f : 1);
		agent.MoveTo( target );
		Face( WorldPosition + agent.Velocity );
	}

	public void Halt() => Agent?.Stop();

	public void Face( Vector3 target )
	{
		var direction = (target - WorldPosition).WithZ( 0 );
		if ( direction.Length < 1 ) return;
		WorldRotation = Rotation.Slerp( WorldRotation, Rotation.LookAt( direction.Normal ), MathF.Min( 1, Time.Delta * 12 ) );
	}

	public static float Flat( Vector3 v ) => v.WithZ( 0 ).Length;

	// ---- combat ----

	public bool AttackReady => attackReady;

	/// <summary>Starts an attack animation and its cooldown.</summary>
	protected void Swing( Motion motion, float cooldown )
	{
		attackReady = cooldown;
		actionDone = MathF.Min( cooldown, 0.8f );
		playing = null;
		Play( motion, false );
	}

	public void Hurt( GameObject victim, float damage )
	{
		foreach ( var target in victim.GetComponents<IDamageable>() )
			target.OnDamage( new DamageInfo( damage, GameObject, GameObject ) { Position = victim.WorldPosition, Origin = WorldPosition } );
	}

	public static bool Alive( GameObject go )
	{
		if ( !go.IsValid() || !go.Active ) return false;
		if ( go.GetComponent<Creature>() is { } creature ) return !creature.Dead;
		return go.GetComponent<IDamageable>() is { Health: > 0 };
	}

	/// <summary>The nearest living thing matching a test, creatures and players alike.</summary>
	public GameObject Nearest( Vector3 from, float radius, Func<GameObject, bool> wanted )
	{
		var creatures = Scene.GetAll<Creature>().Where( c => c != this && !c.Dead ).Select( c => c.GameObject );
		var players = Scene.GetAll<PlayerController>().Select( p => p.GameObject );
		return creatures.Concat( players )
			.Where( g => g.WorldPosition.Distance( from ) <= radius && Alive( g ) && wanted( g ) )
			.OrderBy( g => g.WorldPosition.DistanceSquared( from ) ).FirstOrDefault();
	}

	// ---- animation ----

	bool Play( Motion motion, bool loop )
	{
		if ( Body is not { } body || body.Model is null ) return false;
		var clip = Catalog.Pick( body.Sequence.SequenceNames, motion );
		if ( clip is null && motion == Motion.Run ) clip = Catalog.Pick( body.Sequence.SequenceNames, Motion.Walk );
		if ( clip is null ) return false;
		body.Sequence.Name = clip;
		body.Sequence.Looping = loop;
		return true;
	}

	void Loop( Motion motion )
	{
		if ( playing == motion ) return;
		playing = motion;
		if ( !Play( motion, true ) && motion != Motion.Idle ) Play( Motion.Idle, true );
	}
}
