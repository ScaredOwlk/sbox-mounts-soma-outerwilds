namespace OverlordMount;

public enum Order { Follow, Charge }

/// <summary>
/// Follow: stand around the master and see off anything hostile. Charge: run the given way and attack
/// whatever is met, friend or foe. Blues raise the fallen before anything else.
/// Minions serve an overlord if one is about, otherwise a player wearing the gauntlet.
/// </summary>
public sealed class Minion : Creature
{
	public const float Sight = 450;

	[Property] public Order Order { get; set; }
	Vector3 destination;
	GameObject target;
	TimeUntil look, masterCheck, charge, healReady;

	bool latched, airborne, raising;
	TimeSince leaping;
	Vector3 leapFrom;
	TimeUntil rising;

	protected override float CorpseTime => 45; // time for a blue to get there
	protected override bool Alert => target.IsValid();
	protected override bool Clinging => latched;
	protected override bool Sprinting => Order == Order.Charge && target is null;

	/// <summary>Blues keep out of trouble: only a foe right on top of them is worth a fight.</summary>
	const float BlueNerve = 110, BlueGiveUp = 200;
	bool Cautious => Role == Role.MinionBlue;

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
		if ( Dead || Cautious || !Alive( foe ) || target == foe ) return;
		Charge( foe.WorldPosition );
		target = foe;
	}

	public void Recall()
	{
		Order = Order.Follow;
		target = null;
		Release();
	}

	/// <summary>Freshly brought back: get up before doing anything.</summary>
	public void Raised() => raising = true;

	/// <summary>What a charging minion goes for.</summary>
	bool Victim( GameObject go )
	{
		if ( go == Master ) return false;
		if ( go.GetComponent<Creature>() is { } creature && creature is Minion && creature.Team == Team ) return false;
		// A player's horde is indiscriminate. A computer overlord's picks sides.
		if ( Master?.GetComponent<PlayerController>() is null ) return Foe( go );
		if ( go.GetComponent<PlayerController>() is not null ) return false;
		return go.GetComponent<Creature>()?.Master != Master;
	}

	static bool HasGauntlet( GameObject player ) => player.GetComponentInChildren<Gauntlet>( true ) is not null;

	/// <summary>An overlord comes first; without one, a player wearing the gauntlet.</summary>
	void ChooseMaster()
	{
		if ( Team != Team.Horde || !masterCheck ) return;
		masterCheck = 1;
		var overlord = Scene.GetAll<Npc>().Where( n => n.Role == Role.Overlord && n.Team == Team.Horde && !n.Dead )
			.OrderBy( n => n.WorldPosition.DistanceSquared( WorldPosition ) ).FirstOrDefault();
		var wanted = overlord?.GameObject;
		if ( wanted is null )
		{
			if ( Master.IsValid() && Master.GetComponent<PlayerController>() is not null && HasGauntlet( Master ) ) return;
			wanted = Scene.GetAll<PlayerController>().Select( p => p.GameObject )
				.Where( p => HasGauntlet( p ) && p.WorldPosition.Distance( WorldPosition ) < 1500 )
				.OrderBy( p => p.WorldPosition.DistanceSquared( WorldPosition ) ).FirstOrDefault();
		}
		if ( wanted == Master ) return;
		Master = wanted;
		Recall();
	}

	protected override void Act()
	{
		if ( raising )
		{
			raising = false;
			rising = Perform( Move.Revived, 0.5f, 3 );
		}
		if ( !rising || latched || airborne ) return;
		ChooseMaster();

		if ( Role == Role.MinionBlue && Tend() ) return;

		if ( !Alive( target ) || (Cautious && Flat( target.WorldPosition - WorldPosition ) > BlueGiveUp) ) target = null;

		if ( Order == Order.Follow )
		{
			// Defend: anything hostile near us or the master.
			var leash = Master.IsValid() ? Master.WorldPosition : WorldPosition;
			if ( target is null && look )
			{
				look = 0.3f;
				target = Nearest( WorldPosition, Cautious ? BlueNerve : Sight, g => Foe( g ) && g.WorldPosition.Distance( leash ) < 650 );
			}
			if ( target is not null && WorldPosition.Distance( leash ) > 900 ) target = null;
			if ( target is not null ) Fight( target );
			else if ( Master.IsValid() )
			{
				var slot = Slot();
				MoveTo( slot, 24, Flat( slot - WorldPosition ) < 140 );
				if ( Flat( slot - WorldPosition ) < 40 ) Face( Master.WorldPosition + Master.WorldRotation.Forward * 500 );
			}
			return;
		}

		if ( target is null && look )
		{
			look = 0.25f;
			target = Nearest( WorldPosition, Cautious ? BlueNerve : Role == Role.MinionRed ? Sight : Sight * 0.6f, Victim );
		}
		if ( target is null ) MoveTo( destination, 40 );
		else Fight( target );
	}

	/// <summary>Where this minion stands: a sunflower spiral around the master.</summary>
	Vector3 Slot()
	{
		var horde = Of( Scene, Master ).Where( m => !m.Dead && m.Order == Order.Follow ).ToList();
		int i = Math.Max( horde.IndexOf( this ), 0 );
		float radius = 80 + 28 * MathF.Sqrt( i ), angle = i * 2.39996f;
		return Master.WorldPosition + new Vector3( MathF.Cos( angle ), MathF.Sin( angle ), 0 ) * radius;
	}

	bool Tend()
	{
		var fallen = Scene.GetAll<Corpse>()
			.Where( c => c.IsMinion && c.Team == Team && (!c.Healer.IsValid() || c.Healer == this || c.Healer.Dead)
				&& c.WorldPosition.Distance( WorldPosition ) < 1200 )
			.OrderBy( c => c.WorldPosition.DistanceSquared( WorldPosition ) ).FirstOrDefault();
		if ( fallen is not null )
		{
			fallen.Healer = this;
			if ( Flat( fallen.WorldPosition - WorldPosition ) > 55 ) MoveTo( fallen.WorldPosition, 45 );
			else if ( !Acting && healReady )
			{
				Halt();
				Face( fallen.WorldPosition );
				var length = Perform( Move.ResurrectStart, 1.2f, 2.5f );
				healReady = length + 0.3f;
				After( length, () =>
				{
					if ( !fallen.IsValid() ) return;
					fallen.Raise( Master );
					Perform( Move.ResurrectEnd, 0, 2 );
				} );
			}
			return true;
		}

		if ( !healReady || Acting ) return false;
		var hurt = Everyone( Scene ).Where( g => g != GameObject && g.WorldPosition.Distance( WorldPosition ) < 200 && Alive( g ) )
			.Where( g => g == Master || g.GetComponent<Creature>() is { } c && c.Team == Team )
			.FirstOrDefault( g => g.GetComponent<IDamageable>() is { } d && d.Health < d.MaxHealth );
		if ( hurt is null ) return false;
		healReady = 2.5f;
		Perform( Move.ResurrectEnd, 0, 1.5f );
		if ( hurt.GetComponent<Creature>() is { } creature ) creature.Heal( 20 );
		else if ( hurt.GetComponent<IDamageable>() is { } health ) health.Health = MathF.Min( health.Health + 5, health.MaxHealth );
		return false;
	}

	void Fight( GameObject foe )
	{
		if ( Acting ) { Face( foe.WorldPosition ); return; }
		var distance = Flat( foe.WorldPosition - WorldPosition );
		var reach = 55 + (foe.GetComponent<Creature>()?.Height ?? 70) * 0.2f;
		Face( foe.WorldPosition );

		switch ( Role )
		{
			case Role.MinionRed:
				if ( distance > 380 ) { MoveTo( foe.WorldPosition ); return; }
				Halt();
				if ( !AttackReady ) return;
				if ( distance < reach ) Strike( Move.Attack, Cooldown, () => Hit( foe, Damage * 0.6f, reach + 20 ) );
				else Strike( Move.Ranged, Cooldown, () =>
				{
					if ( !Alive( foe ) ) return;
					var from = WorldPosition + Vector3.Up * Height * 0.8f + WorldRotation.Forward * 16;
					Fireball.Throw( this, from, foe.WorldPosition + Vector3.Up * 36 - from, Damage, 48, Victim );
				} );
				break;

			case Role.MinionGreen:
				if ( distance > 180 ) { MoveTo( foe.WorldPosition ); return; }
				if ( !charge || distance < reach )
				{
					if ( distance > reach ) { MoveTo( foe.WorldPosition, 40 ); return; }
					if ( AttackReady ) Strike( Move.Attack, Cooldown, () => Hit( foe, Damage, reach + 20 ) );
					return;
				}
				charge = 4;
				Leave();
				leaping = 0;
				leapFrom = WorldPosition;
				airborne = true;
				Perform( Move.Leap, 0.45f, 0.6f );
				break;

			default:
				if ( distance > reach )
				{
					// A running blow into the fight, where the model has one.
					if ( charge && AttackReady && distance < 150 && Has( Move.RunAttack ) )
					{
						charge = 5;
						Strike( Move.RunAttack, Cooldown, () => Hit( foe, Damage * 1.5f, reach + 40 ), 0.6f );
					}
					else MoveTo( foe.WorldPosition, 40 );
					return;
				}
				Halt();
				if ( AttackReady ) Strike( Move.Attack, Cooldown, () => Hit( foe, Damage, reach + 20 ) );
				break;
		}
	}

	protected override void OnUpdate()
	{
		base.OnUpdate();
		if ( !IsValid || IsProxy || Dead ) return;
		if ( !airborne && !latched ) return;
		if ( !Alive( target ) ) Release();
		else if ( airborne ) Leap( target );
		else Ride( target );
	}

	/// <summary>Where a rider sits: on the victim's back.</summary>
	static Vector3 Back( GameObject foe )
	{
		var height = foe.GetComponent<Creature>()?.Height ?? 72;
		return foe.WorldPosition + Vector3.Up * height * 0.55f - foe.WorldRotation.Forward * 14;
	}

	/// <summary>Take the body off the ground so it can be carried by hand.</summary>
	void Leave()
	{
		Movement?.Stop();
		if ( Navigation is { } navigation ) navigation.Enabled = false;
		if ( GetComponent<Rigidbody>() is { } body ) body.Enabled = false;
		if ( GetComponent<Collider>() is { } hull ) hull.Enabled = false;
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
		Strike( Move.Latch, Cooldown, () => { if ( latched && Alive( foe ) ) Hurt( foe, Damage * 1.5f ); } ); // from behind
	}

	/// <summary>Get down off whatever we were stabbing.</summary>
	void Release()
	{
		if ( !latched && !airborne ) return;
		latched = airborne = false;
		WorldPosition = Scene.NavMesh.GetClosestPoint( WorldPosition ) ?? WorldPosition;
		if ( GetComponent<Collider>( true ) is { } hull ) hull.Enabled = true;
		if ( GetComponent<Rigidbody>( true ) is { } body ) body.Enabled = true;
		if ( Navigation is { } navigation ) navigation.Enabled = true;
	}
}
