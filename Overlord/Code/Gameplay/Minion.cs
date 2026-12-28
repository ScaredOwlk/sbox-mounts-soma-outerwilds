namespace OverlordMount;

public enum Order { Follow, Charge }

/// <summary>
/// Follow: stand around the master. Charge: run the given way and attack whatever is met,
/// friend or foe. Blues tend the horde in either order.
/// </summary>
public sealed class Minion : Creature
{
	public const float Sight = 450;

	[Property] public Order Order { get; set; }
	Vector3 destination;
	GameObject target;
	TimeUntil look;

	bool latched;
	TimeSince leaping;
	bool airborne;
	Vector3 leapFrom;

	protected override float CorpseTime => 45; // time for a blue to get there

	public static IEnumerable<Minion> Of( Scene scene, GameObject master ) => scene.GetAll<Minion>().Where( m => m.Master == master );

	public void Charge( Vector3 point )
	{
		if ( Dead ) return;
		Order = Order.Charge;
		destination = point;
		target = null;
		Release();
	}

	/// <summary>Attack one particular foe (how a computer overlord commands).</summary>
	public void Attack( GameObject foe )
	{
		if ( Dead || !Alive( foe ) || target == foe ) return;
		Charge( foe.WorldPosition );
		target = foe;
	}

	public void Recall()
	{
		Order = Order.Follow;
		target = null;
		Release();
	}

	bool Victim( GameObject go )
	{
		if ( go == Master ) return false;
		if ( go.GetComponent<Creature>() is not { } creature ) return Team == Team.Hostile; // a player
		// A player's horde is indiscriminate, sparing only its own. A computer master's minions pick sides.
		if ( Master?.GetComponent<PlayerController>() is not null ) return creature.Master != Master;
		return creature.Master != Master && creature.Team != Team && creature.Team != Team.Friendly;
	}

	/// <summary>A loose horde minion joins the closest player or friendly overlord.</summary>
	void FindMaster()
	{
		if ( Team != Team.Horde || !look ) return;
		Master = Nearest( WorldPosition, 700, g => g.GetComponent<PlayerController>() is not null
			|| g.GetComponent<Npc>() is { Role: Role.Overlord, Team: Team.Horde } );
	}

	protected override void Think()
	{
		if ( !Master.IsValid() ) FindMaster();

		if ( Role == Role.MinionBlue && Tend() ) return;

		if ( !Alive( target ) )
		{
			target = null;
			Release();
		}

		if ( Order == Order.Follow && Master.IsValid() )
		{
			MoveTo( Slot(), 24 );
			if ( Flat( Slot() - WorldPosition ) < 40 ) Face( Master.WorldPosition + Master.WorldRotation.Forward * 500 );
			return;
		}

		if ( target is null && look )
		{
			look = 0.25f;
			target = Nearest( WorldPosition, Role == Role.MinionRed ? Sight : Sight * 0.6f, Victim );
		}
		if ( target is null ) MoveTo( destination, 40 );
		else Fight( target );
	}

	/// <summary>Where this minion stands: a sunflower spiral behind and around the master.</summary>
	Vector3 Slot()
	{
		var horde = Of( Scene, Master ).Where( m => !m.Dead && m.Order == Order.Follow ).ToList();
		int i = Math.Max( horde.IndexOf( this ), 0 );
		float radius = 70 + 14 * MathF.Sqrt( i ) * 2, angle = i * 2.39996f;
		return Master.WorldPosition + new Vector3( MathF.Cos( angle ), MathF.Sin( angle ), 0 ) * radius;
	}

	bool Tend()
	{
		var fallen = Scene.GetAll<Minion>()
			.Where( m => m.Dead && m.Master == Master && m.WorldPosition.Distance( WorldPosition ) < 700 )
			.OrderBy( m => m.WorldPosition.DistanceSquared( WorldPosition ) ).FirstOrDefault();
		if ( fallen is not null )
		{
			if ( WorldPosition.Distance( fallen.WorldPosition ) > 50 ) MoveTo( fallen.WorldPosition, 30 );
			else if ( AttackReady )
			{
				Halt();
				Swing( Motion.Heal, 2 );
				fallen.Revive( fallen.MaxHealth * 0.5f );
				if ( Order == Order.Follow ) fallen.Recall();
			}
			return true;
		}

		if ( !AttackReady ) return false;
		var hurt = Of( Scene, Master ).Where( m => !m.Dead && m != this && m.Health < m.MaxHealth && m.WorldPosition.Distance( WorldPosition ) < 200 )
			.OrderBy( m => m.Health / m.MaxHealth ).FirstOrDefault();
		if ( hurt is not null )
		{
			Swing( Motion.Heal, 1.5f );
			hurt.Heal( 20 );
		}
		else if ( Master?.GetComponent<IDamageable>() is { } master && Alive( Master ) && master.Health < master.MaxHealth
			&& Master.WorldPosition.Distance( WorldPosition ) < 200 )
		{
			Swing( Motion.Heal, 1.5f );
			if ( Master.GetComponent<Creature>() is { } c ) c.Heal( 10 );
			else master.Health = MathF.Min( master.Health + 5, master.MaxHealth );
		}
		return false;
	}

	void Fight( GameObject foe )
	{
		var distance = Flat( foe.WorldPosition - WorldPosition );
		if ( latched ) { Ride( foe ); return; }
		if ( airborne ) { Leap( foe ); return; }
		Face( foe.WorldPosition );

		switch ( Role )
		{
			case Role.MinionRed:
				if ( distance > 380 ) { MoveTo( foe.WorldPosition ); return; }
				Halt();
				if ( !AttackReady ) return;
				Swing( Motion.Ranged, Cooldown );
				var from = WorldPosition + Vector3.Up * Height * 0.8f + WorldRotation.Forward * 16;
				Fireball.Throw( this, from, foe.WorldPosition + Vector3.Up * 36 - from, Damage, 48, Victim );
				break;

			case Role.MinionGreen:
				if ( distance > 180 ) { MoveTo( foe.WorldPosition ); return; }
				airborne = true;
				leaping = 0;
				leapFrom = WorldPosition;
				if ( Agent is { } agent ) agent.UpdatePosition = false;
				Swing( Motion.Jump, 0.4f );
				break;

			default:
				if ( distance > 55 ) { MoveTo( foe.WorldPosition, 40 ); return; }
				Halt();
				if ( !AttackReady ) return;
				Swing( Motion.Melee, Cooldown );
				Hurt( foe, Damage );
				break;
		}
	}

	/// <summary>Where a rider sits: on the victim's back.</summary>
	static Vector3 Back( GameObject foe )
	{
		var height = foe.GetComponent<Creature>()?.Height ?? 72;
		return foe.WorldPosition + Vector3.Up * height * 0.55f - foe.WorldRotation.Forward * 14;
	}

	void Leap( GameObject foe )
	{
		float t = MathF.Min( leaping / 0.4f, 1 );
		WorldPosition = Vector3.Lerp( leapFrom, Back( foe ), t ) + Vector3.Up * MathF.Sin( t * MathF.PI ) * 40;
		if ( t < 1 ) return;
		airborne = false;
		latched = true;
	}

	void Ride( GameObject foe )
	{
		WorldPosition = Back( foe );
		WorldRotation = Rotation.FromYaw( foe.WorldRotation.Yaw() );
		if ( !AttackReady ) return;
		Swing( Motion.Latch, Cooldown );
		Hurt( foe, Damage * 1.5f ); // from behind
	}

	/// <summary>Get down off whatever we were stabbing.</summary>
	void Release()
	{
		if ( !latched && !airborne ) return;
		latched = airborne = false;
		if ( Agent is not { } agent ) return;
		WorldPosition = Scene.NavMesh.GetClosestPoint( WorldPosition ) ?? WorldPosition;
		agent.SetAgentPosition( WorldPosition );
		agent.UpdatePosition = true;
	}

	protected override void Die( Motion motion )
	{
		Release();
		target = null;
		base.Die( motion );
	}

	public override void Revive( float health )
	{
		base.Revive( health );
		if ( Agent is { } agent ) agent.UpdatePosition = true;
	}
}
