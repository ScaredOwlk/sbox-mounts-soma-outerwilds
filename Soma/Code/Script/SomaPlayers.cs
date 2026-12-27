namespace Soma;

/// <summary>The player a creature is dealing with. Feet and Eye are world positions.</summary>
public struct SomaTarget
{
	public GameObject Object;
	public PlayerController Controller;
	public Vector3 Feet;
	public Vector3 Eye;
	public Vector3 Velocity;
}

/// <summary>Finds players, tests line of sight and hurts them.</summary>
public static class SomaPlayers
{
	/// <summary>The nearest living player. Falls back to the camera in scenes without a PlayerController.</summary>
	public static bool TryFind( Scene scene, Vector3 from, out SomaTarget target )
	{
		target = default;
		var best = float.MaxValue;
		var anyController = false;

		foreach ( var controller in scene.GetAllComponents<PlayerController>() )
		{
			anyController = true;
			var go = controller.GameObject;
			var health = go.GetComponent<Component.IDamageable>();
			if ( health != null && health.MaxHealth > 0f && health.Health < 1f ) continue;

			var distance = (controller.WorldPosition - from).LengthSquared;
			if ( distance >= best ) continue;
			best = distance;

			target = new SomaTarget
			{
				Object = go,
				Controller = controller,
				Feet = controller.WorldPosition,
				Eye = controller.WorldPosition + Vector3.Up * (controller.IsDucking ? 36f : 64f),
				Velocity = controller.Velocity,
			};
		}

		if ( target.Object.IsValid() ) return true;

		// Everyone is dead: report nobody rather than chasing the death camera.
		if ( anyController || !scene.Camera.IsValid() ) return false;

		var eye = scene.Camera.WorldPosition;
		target = new SomaTarget { Object = scene.Camera.GameObject, Eye = eye, Feet = eye - Vector3.Up * 64f };
		return true;
	}

	/// <summary>True if the world doesn't block the line between two points.</summary>
	public static bool LineOfSight( Scene scene, GameObject self, Vector3 from, Vector3 to )
	{
		var hit = scene.Trace.Ray( from, to )
			.IgnoreGameObjectHierarchy( self )
			.WithoutTags( "trigger", "npc", "player", "playercontroller", "ragdoll" )
			.Run();
		return !hit.Hit;
	}

	/// <summary>Deals damage to the target. False if it has nothing that can be hurt.</summary>
	public static bool Damage( SomaTarget target, GameObject attacker, float amount )
	{
		if ( amount <= 0f || !target.Object.IsValid() ) return false;

		var damageable = target.Object.GetComponent<Component.IDamageable>();
		if ( damageable == null ) return false;

		var info = new DamageInfo( amount, attacker, attacker )
		{
			Position = target.Eye,
			Origin = attacker.WorldPosition + Vector3.Up * 50f,
		};
		damageable.OnDamage( info );
		return true;
	}

	/// <summary>True when the damageable target is out of health (or gone).</summary>
	public static bool IsDead( SomaTarget target )
	{
		if ( !target.Object.IsValid() ) return true;
		var health = target.Object.GetComponent<Component.IDamageable>();
		return health != null && health.MaxHealth > 0f && health.Health < 1f;
	}
}
