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
	GameObject target;
	GameObject threat;
	TimeUntil look, move, spell;

	protected override float CorpseTime => Role == Role.Overlord ? 15 : 6;

	void Begin()
	{
		started = true;
		home = wander = WorldPosition;
		spell = 4;
		if ( Role != Role.Overlord || MinionPrefabs is not { Length: > 0 } ) return;
		for ( int i = 0; i < MinionCount; i++ )
		{
			var angle = i * MathF.Tau / MinionCount;
			var at = WorldPosition + new Vector3( MathF.Cos( angle ), MathF.Sin( angle ), 0 ) * 90;
			Summon( MinionPrefabs[i % MinionPrefabs.Length], at, GameObject, Team );
		}
	}

	public static Minion Summon( string prefabPath, Vector3 at, GameObject master, Team team )
	{
		if ( PrefabFile.Load( prefabPath ) is not { } prefab ) return null;
		var go = GameObject.Clone( prefab, new Transform( at ) );
		var minion = go.GetComponent<Minion>();
		if ( minion is not null )
		{
			minion.Master = master;
			minion.Team = team;
		}
		go.NetworkSpawn();
		return minion;
	}

	/// <summary>Allies of the horde (computer overlords among them) hunt enemies; enemies hunt the horde and players.</summary>
	bool Foe( GameObject go )
	{
		if ( Team == Team.Friendly ) return false;
		if ( go.GetComponent<Creature>() is not { } creature ) return Team == Team.Hostile; // a player
		if ( creature.Master == GameObject ) return false;
		return creature.Team == (Team == Team.Hostile ? Team.Horde : Team.Hostile);
	}

	protected override void OnHurt( GameObject attacker )
	{
		threat = attacker;
		if ( Team != Team.Friendly && Alive( attacker ) && attacker != GameObject ) target = attacker;
	}

	protected override void Think()
	{
		if ( !started ) Begin();
		Mana = MathF.Min( Mana + Time.Delta * 4, MaxMana );

		if ( Team == Team.Friendly )
		{
			if ( Alive( threat ) && threat.WorldPosition.Distance( WorldPosition ) < 500 )
				MoveTo( WorldPosition + (WorldPosition - threat.WorldPosition).WithZ( 0 ).Normal * 200 );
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

		var distance = Flat( target.WorldPosition - WorldPosition );
		Face( target.WorldPosition );
		if ( Role == Role.Overlord && spell && Cast( target, distance ) ) return;
		float reach = Height * 0.8f;
		if ( distance > reach ) { MoveTo( target.WorldPosition, reach * 0.8f ); return; }
		Halt();
		if ( !AttackReady ) return;
		Swing( Motion.Melee, Cooldown );
		Hurt( target, Damage );
	}

	/// <summary>An overlord sends his horde at whatever he is fighting.</summary>
	void Command()
	{
		if ( Role != Role.Overlord ) return;
		foreach ( var minion in Minion.Of( Scene, GameObject ) )
		{
			if ( Alive( target ) ) minion.Attack( target );
			else minion.Recall();
		}
	}

	void Wander()
	{
		if ( move )
		{
			move = Game.Random.Float( 3, 7 );
			wander = home + new Vector3( Game.Random.Float( -300, 300 ), Game.Random.Float( -300, 300 ), 0 );
			wander = Scene.NavMesh.GetClosestPoint( wander ) ?? wander;
		}
		MoveTo( wander, 30 );
	}

	bool Cast( GameObject foe, float distance )
	{
		int choice = Game.Random.Int( 0, 2 );
		float cost = choice == 0 ? 25 : 35;
		if ( Mana < cost || distance > Sight ) return false;
		Mana -= cost;
		spell = Game.Random.Float( 4, 7 );
		Halt();
		Swing( Motion.Cast, 1 );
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
		return true;
	}
}
