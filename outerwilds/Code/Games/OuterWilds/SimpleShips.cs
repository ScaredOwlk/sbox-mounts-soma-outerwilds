namespace Unity.OuterWilds;

/// <summary>The other ships. They have no insides: use one to take the controls.</summary>
internal static class SimpleShipData
{
	public static readonly (string Object, string Title)[] Kinds =
	[
		("Structure_IP_GhostShip_v3", "Ghost Ship"),
		("Prefab_HEA_ChertShip", "Chert's Ship"),
		("Sector_GabbroShip", "Gabbro's Ship"),
		("Prefab_HEA_FeldsparShip", "Feldspar's Ship"),
		("Prefab_HEA_RiebeckShip", "Riebeck's Ship")
	];

	public static void Register( GameMount mount, MountContext context, string name, ObjectRef obj )
	{
		var title = Kinds.First( k => k.Object == name ).Title;
		var file = title.ToLowerInvariant().Replace( "'", "" ).Replace( ' ', '_' );
		var model = new ShipModelLoader( obj, "all", true, ship: false );
		context.Add( ResourceType.Model, $"entities/ships/{file}.vmdl", model );
		var prefab = new SimpleShipPrefab( model.Path, title );
		prefab.Tags.Add( "item" );
		context.Add( ResourceType.PrefabFile, $"entities/items/{file}", prefab );
	}
}

/// <summary>
/// A ship with no inside. Use it to fly it, and view switches between the cameras. Knocks and weapons wear down its one
/// hull, which stops it flying when it's gone. Hold use on it to repair it.
/// </summary>
[Title( "Small Ship" )]
public sealed class SimpleShip : Craft, Component.IPressable
{
	const float HoldTime = 0.35f;

	[Sync( SyncFlags.FromHost )] public float Integrity { get; set; } = 1;

	TimeSince sincePressed;
	bool pressing;

	protected override Vector3 EyePoint => new( Size.Maxs.x * 0.6f, Size.Center.y, Size.Maxs.z );
	protected override bool StartsOutside => true;
	protected override bool CanFly => Integrity > 0;
	protected override string Readout() => $"Hull {Integrity * 100:0}%";

	protected override void OnUpdate()
	{
		if ( GetComponent<ModelRenderer>()?.Model is { } model ) Size = model.Bounds;
		Controls();
		if ( !pressing || Input.Down( "use" ) ) return;
		pressing = false;
		// A tap gets in. Holding repairs, when there is something to repair.
		if ( sincePressed < HoldTime && Local() is { } player ) Chair?.Press( new IPressable.Event( player ) );
	}

	protected override void OnFixedUpdate()
	{
		if ( !Seated.IsValid() && Integrity < 1 && Input.Down( "use" ) && Local() is { } player && Aim( player, 4 * Meter ) is not null
			&& (!pressing || sincePressed >= HoldTime) )
		{
			Repair( Time.Delta );
			DebugOverlay.ScreenText( new Vector2( Screen.Width / 2, Screen.Height * 0.7f ), $"Repairing {Integrity * 100:0}%", 18 );
		}
		base.OnFixedUpdate();
	}

	bool IPressable.Press( IPressable.Event e )
	{
		if ( e.Source?.GameObject.Root.GetComponent<PlayerController>() is not { } player ) return false;
		if ( Integrity >= 1 ) Chair?.Press( e );
		else (pressing, sincePressed) = (true, 0);
		return true;
	}

	protected override void Knocked( float speed, Vector3 where )
	{
		if ( speed > 8 ) Lose( (speed - 8) / 40 + 0.1f );
	}

	protected override void Struck( float damage, Vector3 where ) => Lose( damage / 200 );

	void Lose( float amount )
	{
		Integrity = Math.Max( Integrity - amount, 0 );
		if ( Integrity <= 0 ) Unseat();
		Thud( amount > 0.3f );
	}

	[Rpc.Broadcast( NetFlags.HostOnly )]
	void Thud( bool heavy ) => Play( heavy ? "impactheavy" : "impactdamage" );

	[Rpc.Host]
	void Repair( float time ) => Integrity = Math.Min( Integrity + Math.Min( time, 0.1f ) / 4, 1 );
}

internal sealed class SimpleShipPrefab( string model, string title ) : ResourceLoader<GameMount>
{
	PrefabFile prefab;

	protected override object Load()
	{
		var shape = Model.Load( model );
		var builder = new PrefabBuilder().WithName( Path ).WithMetadata( "Title", title ).WithMetadata( "Group", Host.Title ).WithMetadata( "PreviewModel", model );
		using ( builder.Scope() )
		{
			Game.ActiveScene.Enabled = false;
			var root = new GameObject( true, title ) { NetworkMode = NetworkMode.Object };
			root.Tags.Add( "removable" );
			root.AddComponent<SimpleShip>();
			var size = shape.Bounds;
			Craft.AddChair( root, new( size.Maxs.x * 0.5f, size.Center.y, size.Center.z ), new( size.Maxs.x * 0.6f, size.Center.y, size.Maxs.z ),
				new( size.Center.x, size.Maxs.y + Space.Scale, size.Mins.z + 8 ) );
			root.AddComponent<ModelRenderer>().Model = shape;
			root.AddComponent<ModelCollider>().Model = shape;
			var body = root.AddComponent<Rigidbody>();
			body.MassOverride = 2000;
			body.AngularDamping = 2;
		}
		return prefab = builder.Create();
	}

	protected override void Shutdown()
	{
		PrefabBuilder.Destroy( prefab );
		prefab = null;
		base.Shutdown();
	}
}
