using System;
using Sandbox.Npcs;
using Sandbox.Npcs.Layers;

namespace Soma;

public enum SomaNoiseKind { Walk, Run, Land, Gunshot }

/// <summary>Something that could be heard. Position is at the source's feet.</summary>
public record struct SomaNoise( SomaNoiseKind Kind, Vector3 Position, GameObject Source, float Time );

/// <summary>
/// The shared half of every creature's senses. Who exists and what noise they're making is worked out once for
/// everybody, a few times a second, instead of by each creature.
/// </summary>
public static class SomaSenses
{
	const float M = SomaEntity.Metre;

	/// <summary>Guns whose class name contains one of these never count as gunfire.</summary>
	public static readonly string[] QuietWeapons = ["stun", "taser", "tool", "phys", "grav", "camera"];

	/// <summary>Players, and every NPC that isn't one of ours.</summary>
	public static readonly List<GameObject> Targets = [];

	/// <summary>Footsteps and landings from the last second.</summary>
	public static readonly List<SomaNoise> Noises = [];

	sealed class Body { public bool Airborne; public float NextStep; }

	static readonly Dictionary<GameObject, Body> bodies = new();
	static Scene scene;
	static float nextScan, nextListen;

	public static void Update( Scene current )
	{
		if ( current != scene )
		{
			scene = current;
			nextScan = nextListen = 0f;
			bodies.Clear();
			Noises.Clear();
		}

		var now = Time.Now;
		if ( now >= nextScan || nextScan > now + 1f ) { nextScan = now + 0.5f; Scan(); }
		if ( now >= nextListen || nextListen > now + 1f ) { nextListen = now + 0.1f; MakeNoises( now ); }
	}

	static void Scan()
	{
		Targets.Clear();
		foreach ( var player in scene.GetAllComponents<PlayerController>() )
			Targets.Add( player.GameObject );

		var ours = scene.GetAllComponents<SomaNpc>().ToArray();

		foreach ( var other in scene.GetAllComponents<BaseNpc>() )
		{
			if ( other is SomaNpc ) continue;
			Targets.Add( other.GameObject );

			// Make it mutual: anyone with no opinion about our monsters should shoot them.
			foreach ( var monster in ours )
				if ( other.GetDisposition( monster.GameObject ) == Disposition.Neutral )
					other.SetRelationship( monster.GameObject, Disposition.Hostile );
		}

		foreach ( var gone in bodies.Keys.Where( k => !k.IsValid() ).ToList() )
			bodies.Remove( gone );
	}

	static void MakeNoises( float now )
	{
		Noises.RemoveAll( n => now - n.Time > 1f || !n.Source.IsValid() );

		foreach ( var go in Targets )
		{
			if ( !go.IsValid() ) continue;
			if ( !bodies.TryGetValue( go, out var body ) ) bodies[go] = body = new Body();

			var player = go.GetComponent<PlayerController>();
			var velocity = player.IsValid() ? player.Velocity : BaseNpc.GetVelocity( go );
			var speed = velocity.WithZ( 0 ).Length;

			if ( player.IsValid() )
			{
				// A landing: they were falling and now they're standing.
				if ( !player.IsOnGround && velocity.z < -150f ) body.Airborne = true;
				else if ( player.IsOnGround && body.Airborne )
				{
					body.Airborne = false;
					Noises.Add( new( SomaNoiseKind.Land, go.WorldPosition, go, now ) );
				}

				if ( !player.IsOnGround || player.IsDucking ) continue; // sneaking is silent
			}

			if ( speed < 40f || now < body.NextStep ) continue;
			body.NextStep = now + 0.5f;

			var running = player.IsValid() ? speed > player.WalkSpeed * 1.15f : speed > 150f;
			Noises.Add( new( running ? SomaNoiseKind.Run : SomaNoiseKind.Walk, go.WorldPosition, go, now ) );
		}
	}

	/// <summary>True if whoever fired is holding something that isn't really a gun.</summary>
	public static bool IsQuietShooter( GameObject shooter ) =>
		shooter.IsValid() && shooter.GetComponentsInChildren<BaseCombatWeapon>().Any( w =>
			QuietWeapons.Any( q => w.GetType().Name.Contains( q, StringComparison.OrdinalIgnoreCase ) ) );
}

/// <summary>
/// One creature's senses: who it is after, and what it has heard. Added on demand with <see cref="For"/>.
/// </summary>
public sealed class SomaPerception : Component
{
	const float M = SomaEntity.Metre;

	GameObject current;
	GameObject attacker;
	TimeUntil forgetAttacker;
	TimeUntil nextChoice;
	float heardUpTo;
	float lastShot;

	public static SomaPerception For( GameObject go ) => go.GetOrAddComponent<SomaPerception>();

	/// <summary>Whoever hurt us takes priority for a while.</summary>
	public void ReportAttack( GameObject who )
	{
		if ( !who.IsValid() ) return;
		attacker = current = who;
		forgetAttacker = 8f;
		nextChoice = 0.3f;
	}

	/// <summary>The player or NPC to deal with right now, with up to date positions.</summary>
	public bool TryGetTarget( out SomaTarget target )
	{
		target = default;
		SomaSenses.Update( Scene );

		if ( !IsAlive( current ) || nextChoice )
		{
			nextChoice = Game.Random.Float( 0.25f, 0.4f ); // spread creatures out over frames
			current = Choose();
		}

		// Scenes without any PlayerController or NPC: the camera, as before.
		if ( current == null )
			return SomaSenses.Targets.Count == 0 && SomaPlayers.TryFind( Scene, WorldPosition, out target );

		var player = current.GetComponent<PlayerController>();
		var npc = current.GetComponent<Sandbox.Npcs.BaseNpc>();
		var height = player.IsValid() ? (player.IsDucking ? 36f : 64f) : npc.IsValid() ? npc.EyeHeight * 0.9f : 48f;

		target = new SomaTarget
		{
			Object = current,
			Controller = player,
			Feet = current.WorldPosition,
			Eye = current.WorldPosition + Vector3.Up * height,
			Velocity = player.IsValid() ? player.Velocity : Sandbox.Npcs.BaseNpc.GetVelocity( current ),
		};
		return true;
	}

	static bool IsAlive( GameObject go )
	{
		if ( !go.IsValid() || !go.Active ) return false;
		var health = go.GetComponent<Component.IDamageable>();
		return health == null || health.MaxHealth <= 0f || health.Health >= 1f;
	}

	/// <summary>The attacker, else the nearest we can see, else the nearest.</summary>
	GameObject Choose()
	{
		if ( !forgetAttacker && IsAlive( attacker ) ) return attacker;

		var near = SomaSenses.Targets
			.Where( IsAlive )
			.OrderBy( t => (t.WorldPosition - WorldPosition).LengthSquared )
			.ToList();
		if ( near.Count == 0 ) return null;

		var eye = WorldPosition + Vector3.Up * 60f;
		var seen = near.Take( 3 ).FirstOrDefault( t => SomaPlayers.LineOfSight( Scene, GameObject, eye, t.WorldPosition + Vector3.Up * 48f ) );
		var best = seen ?? near[0];

		// Don't flit between two targets at much the same distance.
		if ( IsAlive( current ) && best != current
			&& (best.WorldPosition - WorldPosition).Length > (current.WorldPosition - WorldPosition).Length * 0.7f )
			return current;

		return best;
	}

	/// <summary>
	/// The most important noise since the last call that is close enough to hear. The ranges are in metres.
	/// </summary>
	public bool Listen( float walk, float run, float land, float gunshot, out SomaNoise heard )
	{
		heard = default;
		SomaSenses.Update( Scene );
		var found = false;

		// Gunfire comes from the engine: bullet weapons announce it, melee weapons and tools don't.
		if ( GetComponent<SensesLayer>() is { } senses && senses.Disturbance is { } stimulus
			&& stimulus.Kind == StimulusKinds.Gunshot && stimulus.Expiry > lastShot + 0.05f
			&& stimulus.Source.IsValid() && !stimulus.Source.GetComponent<SomaNpc>().IsValid()
			&& !SomaSenses.IsQuietShooter( stimulus.Source )
			&& (stimulus.Position - WorldPosition).Length <= gunshot * M )
		{
			lastShot = stimulus.Expiry;
			heard = new( SomaNoiseKind.Gunshot, stimulus.Position, stimulus.Source, Time.Now );
			found = true;
		}

		foreach ( var noise in SomaSenses.Noises )
		{
			if ( noise.Time <= heardUpTo || (found && noise.Kind <= heard.Kind) ) continue;

			var range = noise.Kind switch { SomaNoiseKind.Walk => walk, SomaNoiseKind.Run => run, _ => land };
			if ( (noise.Position - WorldPosition).Length > range * M ) continue;

			heard = noise;
			found = true;
		}

		heardUpTo = Time.Now;
		return found;
	}
}
