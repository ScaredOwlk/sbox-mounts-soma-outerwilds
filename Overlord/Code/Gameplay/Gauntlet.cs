namespace OverlordMount;

/// <summary>Primary: the horde charges the way you face. Secondary: tap to call some back, hold to call all.</summary>
public sealed class Gauntlet : BaseCombatWeapon
{
	[Property] public float ChargeDistance { get; set; } = 900;
	[Property] public float HoldTime { get; set; } = 0.35f;

	TimeSince held;

	/// <summary>A few of them answer, not the whole horde at once.</summary>
	static void Answer( IEnumerable<Minion> minions, string tag )
	{
		foreach ( var minion in minions.OrderBy( _ => Game.Random.Int( 0, 1000 ) ).Take( 2 ) )
			minion.Say( tag );
	}
	bool holding;

	protected override void OnControl()
	{
		if ( Owner is not { } player ) return;
		var master = player.GameObject;

		if ( Input.Pressed( "attack1" ) )
		{
			var forward = player.EyeAngles.ToRotation().Forward.WithZ( 0 ).Normal;
			var point = master.WorldPosition + forward * ChargeDistance;
			point = Scene.NavMesh.GetClosestPoint( point ) ?? point;
			foreach ( var minion in Minion.Of( Scene, master ).Where( m => !m.Dead ).ToList() )
				minion.Charge( point );
			Answer( Minion.Of( Scene, master ).Where( m => !m.Dead ), "charge" );
		}

		if ( Input.Pressed( "attack2" ) )
		{
			held = 0;
			holding = true;
			Answer( Minion.Of( Scene, master ).Where( m => !m.Dead && m.Order == Order.Charge ), "recall" );
		}
		if ( !holding ) return;
		var away = Minion.Of( Scene, master ).Where( m => !m.Dead && m.Order == Order.Charge )
			.OrderBy( m => m.WorldPosition.DistanceSquared( master.WorldPosition ) ).ToList();
		if ( held >= HoldTime )
		{
			foreach ( var minion in away ) minion.Recall();
			holding = false;
		}
		else if ( Input.Released( "attack2" ) )
		{
			foreach ( var minion in away.Take( Math.Max( 3, (away.Count + 2) / 3 ) ) ) minion.Recall();
			holding = false;
		}
	}
}
