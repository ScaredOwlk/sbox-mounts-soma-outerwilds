namespace OverlordMount;

internal abstract class PrefabLoader( string title ) : ResourceLoader<OverlordBaseMount>
{
	protected virtual string PreviewModel => null;

	protected sealed override object Load()
	{
		var builder = new PrefabBuilder().WithName( Path ).WithMetadata( "Title", title ).WithMetadata( "Group", Host.Title );
		if ( PreviewModel is { } preview ) builder.WithMetadata( "PreviewModel", preview );
		using ( builder.Scope() )
		{
			Game.ActiveScene.Enabled = false;
			var go = new GameObject( true, title ) { NetworkMode = NetworkMode.Object };
			Build( go );
		}
		return builder.Create();
	}

	protected abstract void Build( GameObject go );

	protected static ModelRenderer Shape( GameObject parent, string model, Vector3 position, Vector3 size, Color tint )
	{
		var child = new GameObject( parent, true, "Shape" );
		var renderer = child.AddComponent<ModelRenderer>();
		renderer.Model = Model.Load( model );
		renderer.Tint = tint;
		child.LocalPosition = position;
		var actual = renderer.Model.Bounds.Size;
		child.LocalScale = new Vector3( size.x / actual.x, size.y / actual.y, size.z / actual.z );
		return renderer;
	}
}

internal sealed class CreaturePrefab( Asset asset, Role role, string title, Asset template = null ) : PrefabLoader( title )
{
	protected override string PreviewModel => Host.PathOf( asset );

	protected override void Build( GameObject go )
	{
		var stats = Stats.For( role );
		var visual = new GameObject( go, true, "Body" );
		var model = asset is null ? null : Model.Load( Host.PathOf( asset ) );
		SkinnedModelRenderer renderer = null;
		float height = stats.Height;
		if ( model is { IsError: false } && model.Bounds.Size.z > 1 )
		{
			// The model's own size: a gnome is small and a yeti is not.
			renderer = visual.AddComponent<SkinnedModelRenderer>();
			renderer.Model = model;
			renderer.UseAnimGraph = false;
			height = Math.Clamp( model.Bounds.Maxs.z, 16, 400 );
		}
		else
		{
			// No model was recognised for this role: a coloured box stands in.
			Shape( visual, "models/dev/box.vmdl", Vector3.Up * height * 0.5f, new Vector3( height * 0.4f, height * 0.4f, height ), stats.Tint );
		}
		float radius = Math.Clamp( height * 0.22f, 6, 48 );

		var hull = go.AddComponent<CapsuleCollider>();
		hull.Start = Vector3.Up * radius;
		hull.End = Vector3.Up * MathF.Max( height - radius, radius );
		hull.Radius = radius;

		var body = go.AddComponent<Rigidbody>();
		body.Locking = new() { Roll = true, Pitch = true };
		body.EnableImpactDamage = false;

		var agent = go.AddComponent<NavMeshAgent>();
		agent.Height = height;
		agent.Radius = radius;
		agent.Acceleration = stats.Speed * 6;
		var navigation = go.AddComponent<NavigationLayer>();
		navigation.RunSpeed = stats.Speed;
		navigation.WalkSpeed = stats.Speed * 0.5f;

		Creature creature = role switch
		{
			Role.MinionBrown or Role.MinionRed or Role.MinionGreen or Role.MinionBlue => go.AddComponent<Minion>(),
			_ => go.AddComponent<Npc>()
		};
		creature.Setup( role, stats );
		creature.Height = height;
		creature.EyeHeight = height * 0.85f;
		creature.DisplayName = go.Name;
		creature.Renderer = renderer;
		creature.PrefabPath = Path;
		// Minions speak from the voice packs; everyone else from the actions their template names.
		creature.Voice = role is Role.MinionBrown or Role.MinionRed or Role.MinionGreen or Role.MinionBlue && Host.MinionVoice.Count > 0
			? Host.MinionVoice.ToList() : Host.VoiceOf( template ).ToList();
		if ( creature is Npc npc && role == Role.Overlord )
		{
			npc.Sequel = Host.Sequel;
			npc.MinionPrefabs = [Host.PrefabPath( Role.MinionBrown ), Host.PrefabPath( Role.MinionRed )];
		}
	}
}

internal sealed class NetherworldGatePrefab( Role colour ) : PrefabLoader( $"Netherworld Gate ({colour.ToString()[6..]})" )
{
	protected override void Build( GameObject go )
	{
		var tint = Stats.For( colour ).Tint;
		Shape( go, "models/dev/box.vmdl", new Vector3( 0, -36, 48 ), new Vector3( 16, 16, 96 ), Color.Gray );
		Shape( go, "models/dev/box.vmdl", new Vector3( 0, 36, 48 ), new Vector3( 16, 16, 96 ), Color.Gray );
		Shape( go, "models/dev/box.vmdl", new Vector3( 0, 0, 102 ), new Vector3( 16, 88, 12 ), tint );
		var light = new GameObject( go, true, "Glow" ) { LocalPosition = Vector3.Up * 60 }.AddComponent<PointLight>();
		light.LightColor = tint * 3;
		light.Radius = 200;
		var button = go.AddComponent<BoxCollider>();
		button.Center = Vector3.Up * 54;
		button.Scale = new Vector3( 20, 88, 108 );
		go.AddComponent<NetherworldGate>().MinionPrefab = Host.PrefabPath( colour );
	}
}

internal sealed class OverlordGatePrefab() : PrefabLoader( "Overlord Gate" )
{
	protected override void Build( GameObject go )
	{
		Shape( go, "models/dev/box.vmdl", new Vector3( 0, -56, 64 ), new Vector3( 24, 24, 128 ), Color.Gray );
		Shape( go, "models/dev/box.vmdl", new Vector3( 0, 56, 64 ), new Vector3( 24, 24, 128 ), Color.Gray );
		Shape( go, "models/dev/box.vmdl", new Vector3( 0, 0, 136 ), new Vector3( 24, 136, 16 ), Color.Cyan );
		var light = new GameObject( go, true, "Glow" ) { LocalPosition = Vector3.Up * 80 }.AddComponent<PointLight>();
		light.LightColor = Color.Cyan * 3;
		light.Radius = 300;
		go.AddComponent<OverlordGate>();
	}
}

internal sealed class GauntletPrefab() : PrefabLoader( "Gauntlet" )
{
	protected override void Build( GameObject go )
	{
		Shape( go, "models/dev/box.vmdl", Vector3.Zero, new Vector3( 12, 8, 8 ), new Color( 0.45f, 0.35f, 0.2f ) );
		var solid = go.AddComponent<BoxCollider>();
		solid.Scale = new Vector3( 12, 8, 8 );
		go.AddComponent<Rigidbody>();
		var gauntlet = go.AddComponent<Gauntlet>();
		gauntlet.UsesAmmo = false;
		gauntlet.UsesClips = false;
		gauntlet.DisplayName = "Gauntlet";
	}
}

internal sealed class DeepWaterPrefab() : PrefabLoader( "Deep Water" )
{
	protected override void Build( GameObject go )
	{
		var size = new Vector3( 512, 512, 96 );
		Shape( go, "models/dev/box.vmdl", Vector3.Up * size.z * 0.5f, size, new Color( 0.1f, 0.3f, 0.8f, 0.35f ) );
		go.AddComponent<DeepWater>().Size = size;
	}
}
