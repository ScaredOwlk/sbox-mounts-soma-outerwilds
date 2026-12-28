namespace OverlordMount;

/// <summary>A ball of fire that bursts on the first victim or wall.</summary>
public sealed class Fireball : Component
{
	Creature owner;
	Vector3 velocity;
	float damage, radius;
	Func<GameObject, bool> wanted;
	TimeSince age;

	public static void Throw( Creature owner, Vector3 from, Vector3 direction, float damage, float radius, Func<GameObject, bool> wanted )
	{
		var go = new GameObject( true, "Fireball" ) { WorldPosition = from };
		var renderer = go.AddComponent<ModelRenderer>();
		renderer.Model = Model.Load( "models/dev/sphere.vmdl" );
		renderer.Tint = new Color( 1, 0.45f, 0.05f );
		go.WorldScale = MathF.Max( radius, 48 ) / 48 * 10 / renderer.Model.Bounds.Size.x;
		var light = go.AddComponent<PointLight>();
		light.LightColor = new Color( 3, 1.2f, 0.2f );
		light.Radius = 120;
		var ball = go.AddComponent<Fireball>();
		ball.owner = owner;
		ball.velocity = direction.Normal * 650;
		ball.damage = damage;
		ball.radius = radius;
		ball.wanted = wanted;
		ball.age = 0;
	}

	protected override void OnUpdate()
	{
		if ( !owner.IsValid() || age > 3 )
		{
			GameObject.Destroy();
			return;
		}
		var next = WorldPosition + velocity * Time.Delta;
		var direct = owner.Nearest( next, 80, g => wanted( g )
			&& Creature.Flat( g.WorldPosition - next ) < 24 && next.z > g.WorldPosition.z && next.z < g.WorldPosition.z + 90 );
		var wall = Scene.Trace.Ray( WorldPosition, next ).IgnoreGameObjectHierarchy( owner.GameObject ).WithoutTags( "trigger", "player" ).Run();
		if ( direct is null && !(wall.Hit && wall.GameObject?.GetComponent<Creature>() is null) )
		{
			WorldPosition = next;
			return;
		}
		var creatures = Scene.GetAll<Creature>().Where( c => c != owner && !c.Dead ).Select( c => c.GameObject );
		foreach ( var victim in creatures.Concat( Scene.GetAll<PlayerController>().Select( p => p.GameObject ) ).ToList() )
			if ( wanted( victim ) && (victim == direct || victim.WorldPosition.Distance( next ) < radius) )
				owner.Hurt( victim, damage );
		GameObject.Destroy();
	}
}

/// <summary>A box of water deep enough to drown in.</summary>
public sealed class DeepWater : Component
{
	[Property] public Vector3 Size { get; set; } = new( 512, 512, 96 );

	public static bool Contains( Scene scene, Vector3 point ) => scene.GetAll<DeepWater>().Any( water =>
	{
		var local = water.WorldTransform.PointToLocal( point );
		return MathF.Abs( local.x ) < water.Size.x / 2 && MathF.Abs( local.y ) < water.Size.y / 2 && local.z > 0 && local.z < water.Size.z;
	} );
}
