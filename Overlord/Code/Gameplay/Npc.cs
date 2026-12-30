namespace OverlordMount;

/// <summary>Enemies, friendlies and computer overlords: wander, notice, fight or flee.</summary>
public sealed class Npc : Creature
{
	[Property] public float Sight { get; set; } = 600;
	/// <summary>Overlord II's spell set instead of the first game's.</summary>
	[Property] public bool Sequel { get; set; }
	[Property] public string[] MinionPrefabs { get; set; }
	[Property] public int MinionCount { get; set; } = 8;
	[Property] public float Mana { get; set; } = 100;
	[Property] public float MaxMana { get; set; } = 100;

	Vector3 home, wander;
	bool started;
	GameObject target, threat, ordered;
	TimeUntil look, move, spell;

	protected override float CorpseTime => Role == Role.Overlord ? 15 : 10;
	protected override bool Alert => target.IsValid();
	protected override bool Fleeing => Team == Team.Friendly && Alive( threat ) && threat.WorldPosition.Distance( WorldPosition ) < 500;

	void Begin()
	{
		started = true;
		home = wander = WorldPosition;
		spell = 4;
		if ( Role != Role.Overlord || MinionPrefabs is not { Length: > 0 } ) return;
		for ( int i = 0; i < MinionCount; i++ )
		{
			var angle = i * MathF.Tau / MinionCount;
			var at = WorldPosition + new Vector3( MathF.Cos( angle ), MathF.Sin( angle ), 0 ) * 110;
			Summon( MinionPrefabs[i % MinionPrefabs.Length], at, GameObject, Team, WorldRotation );
		}
	}

	public static Minion Summon( string prefabPath, Vector3 at, GameObject master, Team team, Rotation facing )
	{
		if ( string.IsNullOrEmpty( prefabPath ) || PrefabFile.Load( prefabPath ) is not { } prefab ) return null;
		var go = GameObject.Clone( prefab, new Transform( at, facing ) );
		var minion = go.GetComponent<Minion>();
		if ( minion is not null )
		{
			minion.Master = master;
			minion.Team = team;
		}
		go.NetworkSpawn();
		return minion;
	}

	protected override void OnHurt( GameObject attacker )
	{
		threat = attacker;
		if ( Team != Team.Friendly && Alive( attacker ) && attacker != GameObject && attacker.GetComponent<Creature>()?.Team != Team )
			target = attacker;
	}

	protected override void Act()
	{
		if ( !started ) Begin();
		Mana = MathF.Min( Mana + Time.Delta * 4, MaxMana );

		if ( Team == Team.Friendly )
		{
			if ( Fleeing ) MoveTo( WorldPosition + (WorldPosition - threat.WorldPosition).WithZ( 0 ).Normal * 200 );
			else Wander();
			return;
		}

		if ( look )
		{
			look = 0.5f;
			if ( !Alive( target ) || target.WorldPosition.Distance( WorldPosition ) > Sight * 1.5f )
				target = Nearest( WorldPosition, Sight, Foe );
			Command();
		}
		if ( !Alive( target ) )
		{
			target = null;
			Wander();
			return;
		}

		Face( target.WorldPosition );
		if ( Acting ) return;
		var distance = Flat( target.WorldPosition - WorldPosition );
		if ( Role == Role.Overlord && spell && Cast( target, distance ) ) return;

		var foe = target;
		float reach = 45 + Height * 0.35f;
		bool shooter = Has( Move.Ranged ) && (!Has( Move.Attack ) || DisplayName.Contains( "archer", StringComparison.OrdinalIgnoreCase ));
		if ( Has( Move.Ranged ) && AttackReady && distance > reach * 2 && distance < 600 && (shooter || Game.Random.Float( 0, 1 ) < 0.02f) )
		{
			Shoot( foe );
			return;
		}
		if ( shooter && distance < 450 && distance > reach )
		{
			Halt();
			return;
		}
		if ( distance > reach ) { MoveTo( foe.WorldPosition, reach * 0.8f ); return; }
		Halt();
		if ( !AttackReady ) return;
		var attack = Has( Move.AttackHurt ) && Health < MaxHealth * 0.35f ? Move.AttackHurt : Has( Move.Attack ) ? Move.Attack : Move.Latch;
		Strike( attack, Cooldown, () => Hit( foe, Damage, reach + 30 ) );
	}

	void Shoot( GameObject foe )
	{
		Strike( Move.Ranged, Cooldown * 1.8f, () =>
		{
			if ( !Alive( foe ) ) return;
			var from = WorldPosition + Vector3.Up * Height * 0.7f + WorldRotation.Forward * 24;
			Fireball.Throw( this, from, foe.WorldPosition + Vector3.Up * 36 - from, Damage, 24, Foe, new Color( 0.5f, 0.4f, 0.3f ) );
			if ( Has( Move.Reload ) ) After( 0.6f, () => Perform( Move.Reload, 0, 1.5f ) );
		} );
	}

	/// <summary>An overlord orders his horde as a player with the gauntlet would, with the gestures to match.</summary>
	void Command()
	{
		if ( Role != Role.Overlord ) return;
		var horde = Minion.Of( Scene, GameObject ).Where( m => !m.Dead ).ToList();
		var foe = Alive( target ) ? target : null;
		if ( foe != ordered )
		{
			ordered = foe;
			if ( horde.Count > 0 && !Acting )
			{
				bool far = foe is not null && Flat( foe.WorldPosition - WorldPosition ) > 350;
				Movement?.Stop();
				Perform( foe is null ? Move.CommandRecall : far && Has( Move.CommandCharge ) ? Move.CommandCharge : Move.CommandSend, 0, 2 );
			}
			if ( foe is null )
				foreach ( var minion in horde ) minion.Recall();
		}
		if ( foe is null ) return;
		foreach ( var minion in horde ) minion.Attack( foe );
	}

	void Wander()
	{
		if ( move )
		{
			move = Game.Random.Float( 8, 20 );
			wander = home + new Vector3( Game.Random.Float( -300, 300 ), Game.Random.Float( -300, 300 ), 0 );
			wander = Scene.NavMesh.GetClosestPoint( wander ) ?? wander;
		}
		if ( Flat( wander - WorldPosition ) > 40 && !Acting ) MoveTo( wander, 30, true );
	}

	bool Cast( GameObject foe, float distance )
	{
		int choice = Game.Random.Int( 0, 2 );
		float cost = choice == 0 ? 25 : 35;
		if ( Mana < cost || distance > Sight ) return false;
		Mana -= cost;
		spell = Game.Random.Float( 4, 7 );
		var move = choice == 2 && Sequel ? Move.Heal : Move.Cast;
		Strike( Has( move ) ? move : Move.Cast, 1, () => Spell( choice, foe ), 0.5f );
		return true;
	}

	void Spell( int choice, GameObject foe )
	{
		if ( !Alive( foe ) ) return;
		var hand = WorldPosition + Vector3.Up * Height * 0.7f + WorldRotation.Forward * 24;
		var aim = foe.WorldPosition + Vector3.Up * 36 - hand;

		if ( !Sequel )
		{
			if ( choice == 0 ) Fireball.Throw( this, hand, aim, 45, 150, Foe );
			else if ( choice == 1 ) ShieldUntil = Time.Now + 6;
			else foreach ( var m in Minion.Of( Scene, GameObject ) ) { m.Heal( 30 ); m.HasteUntil = Time.Now + 8; }
		}
		else
		{
			if ( choice == 0 ) for ( int i = -1; i <= 1; i++ ) Fireball.Throw( this, hand, Rotation.FromYaw( i * 12 ) * aim, 20, 60, Foe );
			else if ( choice == 1 && foe.GetComponent<Npc>() is { Role: not Role.Overlord } thrall )
			{
				thrall.Team = Team; // turned to our side
				thrall.target = null;
				target = null;
			}
			else
			{
				Hurt( foe, 25 );
				Heal( 60 );
			}
		}
	}
}
