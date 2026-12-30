namespace OverlordMount;

/// <summary>
/// A particle effect of the game rebuilt on s&amp;box particles: one emitter for each particle type the
/// effect spawns. The game's own motion rules live in its engine, so this is a likeness, not a copy.
/// </summary>
internal sealed class EffectPrefab( Asset asset ) : PrefabLoader( asset.Name )
{
	protected override void Build( GameObject go )
	{
		var effect = Actions.Effect( asset );
		var byId = new Dictionary<int, ParticleType>();
		foreach ( var type in effect.Types ) byId.TryAdd( type.Id, type );
		var targeted = effect.Types.SelectMany( t => t.Events.Where( e => e.Target != t.Id ).Select( e => e.Target ) ).ToHashSet();

		var queue = new Queue<(ParticleType Type, float Delay, int Count)>();
		foreach ( var type in effect.Types.Where( t => !targeted.Contains( t.Id ) ) ) queue.Enqueue( (type, 0, 1) );
		var done = new HashSet<int>();
		while ( queue.Count > 0 )
		{
			var (type, delay, count) = queue.Dequeue();
			if ( !done.Add( type.Id ) ) continue;
			var again = type.Events.FirstOrDefault( e => e.Target == type.Id );
			foreach ( var step in type.Events )
				if ( step.Target != type.Id && byId.TryGetValue( step.Target, out var next ) )
					queue.Enqueue( (next, delay + Math.Max( step.Start, 0 ), Math.Max( step.Count, 1 )) );

			var (picture, found) = Host.ParticlePicture( type.Cell );
			if ( !found ) continue;

			var child = new GameObject( go, true, type.Name ) { LocalPosition = ModelLoader.Position( type.Position ) };
			var particles = child.AddComponent<ParticleEffect>();
			particles.MaxParticles = 500;
			particles.Lifetime = new ParticleFloat( MathF.Max( type.Life - type.LifeSpread, 0.05f ), type.Life + type.LifeSpread );
			var velocity = ModelLoader.Position( type.Velocity );
			var spread = ModelLoader.Position( type.VelocitySpread );
			particles.InitialVelocity = new ParticleVector3
			{
				X = new ParticleFloat( velocity.x - MathF.Abs( spread.x ), velocity.x + MathF.Abs( spread.x ) ),
				Y = new ParticleFloat( velocity.y - MathF.Abs( spread.y ), velocity.y + MathF.Abs( spread.y ) ),
				Z = new ParticleFloat( velocity.z - MathF.Abs( spread.z ), velocity.z + MathF.Abs( spread.z ) )
			};
			var push = ModelLoader.Position( type.Acceleration );
			if ( push.LengthSquared > 0.01f )
			{
				particles.Force = true;
				particles.ForceDirection = push;
			}
			particles.ApplyShape = true;
			particles.Scale = new ParticleFloat( type.SizeMin * ModelLoader.Scale * 0.5f, type.SizeMax * ModelLoader.Scale * 0.5f );
			particles.ApplyColor = true;
			particles.Tint = new Color( (type.ColourMin.X + type.ColourMax.X) / 2, (type.ColourMin.Y + type.ColourMax.Y) / 2, (type.ColourMin.Z + type.ColourMax.Z) / 2 );

			var emitter = child.AddComponent<ParticleSphereEmitter>();
			emitter.Radius = ModelLoader.Position( type.PositionSpread ).Length;
			emitter.Velocity = 0;
			emitter.Delay = delay;
			emitter.Burst = count;
			// A type that spawns itself keeps going.
			emitter.Loop = again is not null;
			emitter.Duration = again is { Start: > 0.02f } ? again.Start : 1;

			child.AddComponent<ParticleSpriteRenderer>().Sprite = Sprite.FromTexture( picture );
		}
	}
}
