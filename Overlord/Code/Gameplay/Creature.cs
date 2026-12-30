namespace OverlordMount;

public enum Team { Horde, Hostile, Friendly }

public record Stats( float Health, float Speed, float Height, float Damage, float Cooldown, Color Tint )
{
	/// <param name="Height">Only for the box that stands in when a model is missing: real models keep their own size.</param>
	public static Stats For( Role role ) => role switch
	{
		Role.MinionRed => new( 40, 190, 48, 12, 1.6f, Color.Red ),
		Role.MinionGreen => new( 70, 220, 48, 9, 0.8f, Color.Green ),
		Role.MinionBlue => new( 60, 210, 48, 6, 1.2f, Color.Blue ),
		Role.MinionBrown => new( 120, 200, 50, 15, 1.0f, new Color( 0.45f, 0.28f, 0.14f ) ),
		Role.Overlord => new( 800, 150, 100, 40, 1.4f, new Color( 0.3f, 0.3f, 0.35f ) ),
		Role.Friendly => new( 60, 90, 70, 0, 1, Color.Yellow ),
		_ => new( 150, 140, 72, 14, 1.3f, new Color( 0.8f, 0.5f, 0.3f ) )
	};
}

/// <summary>
/// Anything alive. Built on the engine's NPC, so it is solid, can be shot and picked up, and the NPCs of
/// other mounts see it, fight it and are fought by it through the usual factions.
/// </summary>
public abstract class Creature : BaseNpc
{
	[Property] public Role Role { get; set; }
	[Property]
	public Team Team
	{
		get;
		set
		{
			field = value;
			Faction = value switch { Team.Horde => Factions.Ally, Team.Hostile => Factions.Enemy, _ => Factions.Citizen };
		}
	}
	[Property] public float Speed { get; set; } = 150;
	[Property] public float Height { get; set; } = 64;
	[Property] public float Damage { get; set; } = 10;
	[Property] public float Cooldown { get; set; } = 1;
	[Property] public bool CanSwim { get; set; }
	/// <summary>The prefab this was made from, for whoever brings it back to life.</summary>
	[Property] public string PrefabPath { get; set; }
	/// <summary>Whoever commands this creature.</summary>
	[Property] public GameObject Master { get; set; }
	/// <summary>This creature's sounds, "what it is for|sound file".</summary>
	[Property] public List<string> Voice { get; set; } = new();

	TimeUntil quiet;

	/// <summary>Plays one of this creature's sounds whose action is named for the occasion.</summary>
	public void Say( params string[] words )
	{
		if ( !quiet || Voice is null ) return;
		var fitting = Voice.Select( v => v.Split( '|', 2 ) ).Where( v => v.Length == 2 && words.Any( w => v[0].Contains( w, StringComparison.OrdinalIgnoreCase ) ) ).ToList();
		if ( fitting.Count == 0 ) return;
		quiet = 0.4f;
		// A mounted sound has to be loaded by its path; playing an event by name does not reach into mounts.
		var file = SoundFile.Load( fitting[Game.Random.Int( 0, fitting.Count - 1 )][1] );
		if ( file is not null ) Sound.Play( new SoundEvent { Sounds = [file], Volume = 1, Distance = 2000 }, WorldPosition );
	}

	public bool Dead => Health < 1;
	public float ShieldUntil;
	public float HasteUntil;

	Dictionary<Move, string[]> moves;
	TimeUntil attackReady, actionDone, fidget, flinch, pendingAt;
	Action pending;
	float underwater, runSpeed, walkSpeed;
	bool drowned, fidgeting;
	TimeSince switched;
	Move? looping;
	string current;

	protected NavigationLayer Navigation => GetComponent<NavigationLayer>( true );
	protected bool Acting => !actionDone;
	public bool AttackReady => attackReady;

	public void Setup( Role role, Stats stats )
	{
		Role = role;
		Health = MaxHealth = stats.Health;
		Speed = stats.Speed;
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

	string Colour => Role switch
	{
		Role.MinionBrown => "br", Role.MinionRed => "re", Role.MinionGreen => "gr", Role.MinionBlue => "bl", _ => null
	};

	/// <summary>The clips of this model, sorted the first time they are wanted.</summary>
	Dictionary<Move, string[]> Set => moves ??= Renderer?.Model is null ? new() : Moves.Sort( Renderer.Sequence.SequenceNames, Colour );

	public bool Has( Move move ) => Set.ContainsKey( move );

	protected override void OnStart()
	{
		base.OnStart();
		// A clip that carries its creature sets the pace; otherwise the creature's own speed does.
		runSpeed = Pace( Move.Run, Speed, 80, 420 );
		walkSpeed = Pace( Move.Walk, Speed * 0.5f, 30, 200 );
		if ( Movement.IsValid() )
		{
			Movement.RunSpeed = runSpeed;
			Movement.WalkSpeed = walkSpeed;
			Movement.TurnSpeed = 8;
		}
		fidget = Game.Random.Float( 4, 12 );
	}

	float Pace( Move move, float fallback, float min, float max ) =>
		Set.TryGetValue( move, out var clips ) && RootMotion.Find( Renderer.Model, clips[0] ) is { Speed: > 1 } travel
			? Math.Clamp( travel.Speed, min, max ) : fallback;

	/// <summary>The NPC only thinks while it has its feet: not while held, thrown or falling.</summary>
	protected sealed override void Think() => Act();

	protected abstract void Act();

	/// <summary>Whether there is something to be on guard against.</summary>
	protected virtual bool Alert => false;
	protected virtual bool Fleeing => false;
	/// <summary>Hanging on to something, so being off the ground is nothing to panic about.</summary>
	protected virtual bool Clinging => false;

	protected override void OnUpdate()
	{
		base.OnUpdate();
		if ( !IsValid || IsProxy || Dead ) return;
		if ( Drown() ) return;
		if ( pending is not null && pendingAt )
		{
			var then = pending;
			pending = null;
			then();
		}
		Steer();
		Animate();
	}

	/// <summary>Looks where it is going.</summary>
	void Steer()
	{
		if ( Acting || Clinging || IsAirborne || PhysicsCarrier.IsValid() || !Animation.IsValid() ) return;
		if ( Movement.IsValid() ) Movement.TurnSpeed = 8;
		var going = Animation.MoveVelocity.WithZ( 0 );
		if ( going.Length > 25 ) Turn( going.Normal, 12 );
	}

	void Turn( Vector3 direction, float rate )
	{
		var turned = Rotation.Slerp( WorldRotation, Rotation.LookAt( direction ), MathF.Min( 1, Time.Delta * rate ) );
		if ( GetComponent<Rigidbody>() is { MotionEnabled: true, PhysicsBody: { } body } ) body.Rotation = turned;
		else WorldRotation = turned;
	}

	/// <summary>Sent somewhere in a hurry.</summary>
	protected virtual bool Sprinting => false;

	bool Drown()
	{
		var head = WorldPosition + Vector3.Up * Height * 0.75f;
		bool wet = DeepWater.Contains( Scene, head ) || Scene.GetAll<WaterBody>().Any( w => w.Contains( head ) );
		underwater = wet ? underwater + Time.Delta : 0;
		if ( !wet || CanSwim || underwater < 3 ) return false;
		drowned = true;
		Health = 0;
		return true;
	}

	// ---- animation ----

	void Animate()
	{
		if ( Acting ) return;
		float speed = Animation.IsValid() ? Animation.MoveVelocity.WithZ( 0 ).Length : 0;
		bool hurt = Health < MaxHealth * 0.35f;

		if ( Clinging ) Loop( Move.Latch, Move.Attack, Move.Idle );
		else if ( IsAirborne || PhysicsCarrier.IsValid() ) Loop( Move.Panic, Move.RunPanic, Move.Run );
		else if ( underwater > 0 ) Loop( speed > 20 ? Move.Swim : Move.SwimIdle, Move.Swim, Move.Run );
		else if ( speed > 15 )
		{
			if ( Fleeing ) Loop( Move.RunPanic, Move.Run, Move.Walk );
			else if ( Sprinting && Has( Move.Charge ) ) Loop( Move.Charge, Move.Run );
			else if ( speed > (walkSpeed + runSpeed) * 0.5f ) Loop( hurt && Has( Move.RunHurt ) ? Move.RunHurt : Move.Run, Move.Walk );
			else Loop( hurt && Has( Move.WalkHurt ) ? Move.WalkHurt : Move.Walk, Move.Run );
			Match( speed );
		}
		else if ( Fleeing ) Loop( Move.Panic, Move.Idle );
		else if ( Alert ) Loop( Move.IdleCombat, Move.Idle );
		else if ( fidget )
		{
			// Something to do while standing about.
			var length = Set.TryGetValue( Move.Fidget, out var clips ) ? Play( clips[Game.Random.Int( 0, clips.Length - 1 )], false ) : 0;
			actionDone = MathF.Min( length, 6 );
			fidgeting = length > 0;
			fidget = length + Game.Random.Float( 5, 14 );
			looping = null;
		}
		else Loop( hurt && Has( Move.IdleHurt ) ? Move.IdleHurt : Move.Idle, Move.Idle );
	}

	/// <summary>Keeps the feet with the ground.</summary>
	void Match( float speed )
	{
		if ( RootMotion.Find( Renderer.Model, current ) is { Speed: > 1 } travel )
			Renderer.PlaybackRate = Math.Clamp( speed / travel.Speed, 0.6f, 1.8f );
	}

	float Play( string clip, bool loop )
	{
		if ( clip is null || Renderer?.Model is null ) return 0;
		current = clip;
		Renderer.Sequence.Blending = true;
		Renderer.Sequence.Name = clip;
		Renderer.Sequence.Looping = loop;
		Renderer.Sequence.Time = 0;
		Renderer.PlaybackRate = 1;
		return Renderer.Sequence.Duration;
	}

	void Loop( params Move[] wanted )
	{
		foreach ( var move in wanted )
		{
			if ( !Set.TryGetValue( move, out var clips ) ) continue;
			if ( looping == move ) return;
			// Don't flit between gaits while the speed hovers on a boundary.
			if ( looping is not null && switched < 0.25f ) return;
			switched = 0;
			looping = move;
			Play( clips[0], true );
			return;
		}
	}

	/// <summary>
	/// Plays one of the clips for a move through once. If the clip travels, the body goes with it.
	/// </summary>
	/// <returns>How long it takes; the fallback when the model has no such clip.</returns>
	public float Perform( Move move, float fallback = 0, float longest = 3 )
	{
		var length = Set.TryGetValue( move, out var clips ) ? Play( clips[Game.Random.Int( 0, clips.Length - 1 )], false ) : 0;
		if ( length <= 0 ) length = fallback;
		if ( length <= 0 ) return 0;
		length = MathF.Min( length, longest );
		actionDone = length;
		fidgeting = false;
		looping = null;
		if ( RootMotion.Find( Renderer?.Model, current ) is { } travel && travel.Delta.WithZ( 0 ).Length > 12 && Movement.IsValid() )
		{
			// A lunge or a stagger backwards must not turn the body round.
			Movement.TurnSpeed = 0;
			Movement.MoveTo( WorldPosition + WorldRotation * travel.Delta, 4, travel.Speed );
		}
		return length;
	}

	protected void After( float seconds, Action then )
	{
		pending = then;
		pendingAt = seconds;
	}

	// ---- movement ----

	/// <summary>Puts down whatever idle business it was at.</summary>
	void Rouse()
	{
		if ( !fidgeting ) return;
		fidgeting = false;
		actionDone = 0;
	}

	public void MoveTo( Vector3 target, float arrive = 16, bool walk = false )
	{
		if ( !Movement.IsValid() ) return;
		if ( Flat( target - WorldPosition ) <= arrive )
		{
			Halt();
			return;
		}
		Rouse();
		if ( Acting ) return;
		var speed = (walk ? walkSpeed : runSpeed) * (Time.Now < HasteUntil ? 1.3f : 1);
		Movement.MoveTo( target, arrive, speed );
	}

	public void Halt()
	{
		if ( Movement.IsValid() && !Acting ) Movement.Stop();
	}

	public void Face( Vector3 target )
	{
		var direction = (target - WorldPosition).WithZ( 0 );
		// On the move it faces where it is going; only a standing creature turns to look.
		if ( direction.Length < 1 || (!Acting && Animation.IsValid() && Animation.MoveVelocity.WithZ( 0 ).Length > 25) ) return;
		Turn( direction.Normal, 10 );
	}

	public static float Flat( Vector3 v ) => v.WithZ( 0 ).Length;

	// ---- combat ----

	/// <summary>Starts an attack: the clip, the cooldown, and what lands part of the way through it.</summary>
	protected void Strike( Move move, float cooldown, Action blow, float at = 0.45f )
	{
		if ( Movement.IsValid() ) Movement.Stop();
		var length = Perform( move, 0.6f, 2.2f );
		// A horde all shouting at every blow is a din.
		if ( Game.Random.Int( 0, 3 ) == 0 ) Say( "attack", "swing", "swipe", "shoot", "throw", "fire" );
		attackReady = MathF.Max( cooldown, length );
		After( length * at, blow );
	}

	public void Hurt( GameObject victim, float damage )
	{
		if ( !victim.IsValid() ) return;
		foreach ( var target in victim.GetComponents<IDamageable>() )
			target.OnDamage( new DamageInfo( damage, GameObject, GameObject ) { Position = victim.WorldPosition, Origin = WorldPosition } );
	}

	/// <summary>A blow that only lands if the victim is still within reach.</summary>
	protected void Hit( GameObject victim, float damage, float reach )
	{
		if ( Alive( victim ) && Flat( victim.WorldPosition - WorldPosition ) <= reach ) Hurt( victim, damage );
	}

	public void Heal( float amount )
	{
		if ( !Dead ) Health = MathF.Min( Health + amount, MaxHealth );
	}

	protected override void OnDamaging( IDamageable.DamageEvent hit )
	{
		if ( Time.Now < ShieldUntil ) hit.AcceptedDamage *= 0.3f;
		else if ( Has( Move.Block ) && !Acting && Game.Random.Float( 0, 1 ) < 0.3f )
		{
			hit.AcceptedDamage *= 0.3f;
			Perform( Move.Block, 0, 1 );
		}
	}

	protected override void OnDamaged( IDamageable.DamageEvent hit )
	{
		if ( Health < 1 ) return;
		Say( "hit", "hurt", "pain" );
		// Big hits send them reeling; small ones make them flinch, now and then.
		if ( flinch && (!Acting || fidgeting) && hit.AcceptedDamage > 0 )
		{
			flinch = 2;
			if ( hit.AcceptedDamage > MaxHealth * 0.25f && (Has( Move.Knockback ) || Has( Move.Stumble )) )
				Perform( Has( Move.Knockback ) ? Move.Knockback : Move.Stumble, 0, 1.5f );
			else Perform( Has( Move.Hit ) ? Move.Hit : Move.Stumble, 0, 1 );
		}
		OnHurt( hit.Instigator );
	}

	protected virtual void OnHurt( GameObject attacker ) { }

	protected virtual float CorpseTime => 10;

	/// <summary>Dying leaves a body playing its death, which a blue minion can raise again.</summary>
	protected override GameObject CreateRagdoll()
	{
		quiet = 0;
		Say( "death", "die" );
		if ( Renderer?.Model is null ) return null;
		var body = new GameObject( true, $"{DisplayName} corpse" ) { WorldPosition = WorldPosition, WorldRotation = Rotation.FromYaw( WorldRotation.Yaw() ) };
		body.Tags.Add( "ragdoll" );
		var visual = new GameObject( body, true, "Body" );
		visual.LocalPosition = Renderer.GameObject.LocalPosition;
		visual.LocalScale = Renderer.GameObject.LocalScale;
		var skin = visual.AddComponent<SkinnedModelRenderer>();
		skin.Model = Renderer.Model;
		skin.UseAnimGraph = false;
		var wanted = drowned && Has( Move.Drown ) ? Move.Drown : Has( Move.Death ) ? Move.Death : Move.Fall;
		if ( Set.TryGetValue( wanted, out var clips ) )
		{
			skin.Sequence.Name = clips[Game.Random.Int( 0, clips.Length - 1 )];
			skin.Sequence.Looping = false;
		}
		else body.WorldRotation *= Rotation.FromRoll( 90 ); // nothing to play: just fall over

		var corpse = body.AddComponent<Corpse>();
		corpse.Prefab = PrefabPath;
		corpse.Role = Role;
		corpse.Team = Team;
		corpse.Master = Master;
		corpse.Lifetime = CorpseTime;
		body.NetworkSpawn();
		return body;
	}

	public static bool Alive( GameObject go )
	{
		if ( !go.IsValid() || !go.Active ) return false;
		if ( go.GetComponent<BaseNpc>() is { } npc ) return npc.Enabled && npc.Health >= 1;
		return go.GetComponent<IDamageable>() is { Health: > 0 };
	}

	/// <summary>Whether this creature would pick a fight with something: ours by team, anyone else's by faction.</summary>
	public bool Foe( GameObject go )
	{
		if ( Team == Team.Friendly || go == GameObject || go == Master ) return false;
		if ( go.GetComponent<BaseNpc>() is not { } npc ) return Team == Team.Hostile; // a player
		if ( npc is Creature other )
		{
			if ( other.Master == GameObject || (Master.IsValid() && other.Master == Master) ) return false;
			return other.Team != Team && other.Team != Team.Friendly;
		}
		return GetDisposition( go ) == Disposition.Hostile || npc.GetDisposition( GameObject ) == Disposition.Hostile;
	}

	/// <summary>The nearest living thing matching a test: NPCs of any mount, and players.</summary>
	public GameObject Nearest( Vector3 from, float radius, Func<GameObject, bool> wanted ) => Everyone( Scene )
		.Where( g => g != GameObject && g.WorldPosition.Distance( from ) <= radius && Alive( g ) && wanted( g ) )
		.OrderBy( g => g.WorldPosition.DistanceSquared( from ) ).FirstOrDefault();

	internal static IEnumerable<GameObject> Everyone( Scene scene ) =>
		scene.GetAll<BaseNpc>().Select( n => n.GameObject ).Concat( scene.GetAll<PlayerController>().Select( p => p.GameObject ) );
}
