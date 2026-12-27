using Sandbox.Npcs.Layers;

namespace Unity.OuterWilds;

/// <summary>A ghostbird as the NPC tab spawns it. There is one for every ghostbird in the game, and they differ in what they wear.</summary>
internal sealed class GhostbirdPrefab( string model, string title ) : ResourceLoader<GameMount>
{
	const float Health = 750;

	PrefabFile prefab;

	protected override object Load()
	{
		var preview = Model.Load( model );
		var builder = new PrefabBuilder().WithName( Path ).WithMetadata( "Title", title ).WithMetadata( "Group", Host.Title ).WithMetadata( "PreviewModel", model );
		if ( (GhostbirdNpc.Pick( preview, Mount.IsPrisoner( title ) ? "Prisoner_Idle" : "idle_unaware", "idle_unaware", "idle", "stand" ) ?? preview.AnimationNames.FirstOrDefault()) is { } pose ) builder.WithMetadata( "PreviewSequence", pose );
		using ( builder.Scope() )
		{
			Game.ActiveScene.Enabled = false;
			var root = new GameObject( true, title ) { NetworkMode = NetworkMode.Object };
			root.Tags.Add( "npc" );
			root.Tags.Add( "removable" );
			Build( root, preview, title );
		}
		return prefab = builder.Create();
	}

	static void Build( GameObject root, Model model, string title )
	{
		var visual = new GameObject( root, true, "Model" ).AddComponent<SkinnedModelRenderer>();
		visual.Model = model;
		visual.UseAnimGraph = false;

		// A wide bird would have a wider hull than it needs.
		var size = model.Bounds.Size;
		float radius = Math.Min( Math.Min( size.x, size.y ) / 2, 0.6f * Space.Scale );
		float height = Math.Max( size.z, radius * 2 );
		var hull = root.AddComponent<CapsuleCollider>();
		hull.Surface = Surface.FindByName( "flesh" );
		hull.Radius = radius;
		hull.Start = Vector3.Up * radius;
		hull.End = Vector3.Up * (height - radius);

		var body = root.AddComponent<Rigidbody>();
		body.AngularDamping = 2;
		body.Locking = new() { Pitch = true, Roll = true };

		var agent = root.AddComponent<NavMeshAgent>();
		agent.Radius = radius;
		agent.Height = height;
		var movement = root.AddComponent<NavigationLayer>();
		// It only runs when it has someone to run down.
		movement.RunDistance = float.MaxValue;
		movement.WalkSpeed = GhostbirdNpc.PatrolSpeed;
		movement.RunSpeed = GhostbirdNpc.ChaseSpeed;

		var senses = root.AddComponent<SensesLayer>();
		senses.SightRange = GhostbirdNpc.SightRange;
		senses.HearingRange = 15 * Space.Scale;

		var npc = root.AddComponent<GhostbirdNpc>();
		npc.DisplayName = title;
		npc.Prisoner = Mount.IsPrisoner( title );
		npc.Renderer = visual;
		npc.Health = npc.MaxHealth = Health;
		npc.EyeHeight = height * 0.85f;
	}

	protected override void Shutdown()
	{
		PrefabBuilder.Destroy( prefab );
		prefab = null;
		base.Shutdown();
	}
}
