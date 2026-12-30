namespace OverlordMount;

/// <summary>Press to bring a minion of this gate's colour into your horde.</summary>
public sealed class NetherworldGate : Component, Component.IPressable
{
	[Property] public string MinionPrefab { get; set; }
	[Property] public int HordeLimit { get; set; } = 30;

	public bool Press( IPressable.Event e )
	{
		var player = e.Source?.GetComponentInParent<PlayerController>();
		if ( player is null ) return false;
		Summon( player.GameObject );
		return true;
	}

	[Rpc.Host]
	void Summon( GameObject master )
	{
		if ( !master.IsValid() || Minion.Of( Scene, master ).Count( m => !m.Dead ) >= HordeLimit ) return;
		var at = WorldPosition + WorldRotation.Forward * 50 + WorldRotation.Right * Game.Random.Float( -30, 30 );
		Npc.Summon( MinionPrefab, at, master, Team.Horde, WorldRotation );
	}

	IPressable.Tooltip? IPressable.GetTooltip( IPressable.Event e ) => new IPressable.Tooltip( GameObject.Name, "touch_app", "Summon minion" );
}

/// <summary>Standing near restores health, and mana for those that have it.</summary>
public sealed class OverlordGate : Component
{
	[Property] public float Radius { get; set; } = 160;
	[Property] public float HealthPerSecond { get; set; } = 20;
	[Property] public float ManaPerSecond { get; set; } = 15;

	protected override void OnFixedUpdate()
	{
		if ( IsProxy ) return;
		foreach ( var npc in Scene.GetAll<Npc>() )
		{
			if ( npc.Role != Role.Overlord || npc.Dead || npc.WorldPosition.Distance( WorldPosition ) > Radius ) continue;
			npc.Heal( HealthPerSecond * Time.Delta );
			npc.Mana = MathF.Min( npc.Mana + ManaPerSecond * Time.Delta, npc.MaxMana );
		}
		foreach ( var player in Scene.GetAll<PlayerController>() )
		{
			if ( player.WorldPosition.Distance( WorldPosition ) > Radius ) continue;
			if ( player.GetComponent<IDamageable>() is { Health: > 0 } health )
				health.Health = MathF.Min( health.Health + HealthPerSecond * Time.Delta, health.MaxHealth );
		}
	}
}
