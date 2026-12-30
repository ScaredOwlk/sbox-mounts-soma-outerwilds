namespace OverlordMount;

/// <summary>What is left where a creature fell. It fades after a while unless someone raises it.</summary>
public sealed class Corpse : Component
{
	[Property] public string Prefab { get; set; }
	[Property] public Role Role { get; set; }
	[Property] public Team Team { get; set; }
	[Property] public GameObject Master { get; set; }
	[Property] public float Lifetime { get; set; } = 10;

	/// <summary>Who is on the way to raise it.</summary>
	public Minion Healer { get; set; }

	public bool IsMinion => Role is Role.MinionBrown or Role.MinionRed or Role.MinionGreen or Role.MinionBlue;

	TimeSince age;

	protected override void OnStart() => age = 0;

	protected override void OnUpdate()
	{
		if ( !IsProxy && age > Lifetime ) GameObject.Destroy();
	}

	/// <summary>A new body where the old one lay, getting back to its feet.</summary>
	public void Raise( GameObject master )
	{
		var minion = Npc.Summon( Prefab, WorldPosition, master.IsValid() ? master : Master, Team, WorldRotation );
		if ( minion is null ) return;
		minion.Raised();
		GameObject.Destroy();
	}
}
