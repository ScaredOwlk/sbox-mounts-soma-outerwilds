namespace OverlordMount;

/// <summary>A placed piece with several looks: broken, fixed, upgraded and so on. Inspect it to pick one.</summary>
public sealed class MapPiece : Component
{
	[Property] public string PieceName { get; set; }
	[Property] public Model Base { get; set; }
	[Property] public List<Model> Looks { get; set; } = new();
	/// <summary>Solid but never drawn.</summary>
	[Property] public bool Unseen { get; set; }

	/// <summary>0 to 7 as the game's scripts number them; -1 is the piece as the map places it.</summary>
	[Property, ClientEditable, Range( -1, 7 ), Step( 1 )]
	public int Version
	{
		get;
		set
		{
			field = Math.Clamp( value, -1, 7 );
			Show();
		}
	} = -1;

	protected override void OnStart() => Show();

	void Show()
	{
		var model = Version < 0 || Version >= Looks.Count ? Base : Looks[Version];
		if ( GetComponent<ModelRenderer>( true ) is { } renderer )
		{
			if ( model is not null ) renderer.Model = model;
			renderer.Enabled = model is not null && !Unseen;
		}
		if ( GetComponent<ModelCollider>( true ) is { } collider )
		{
			if ( model is not null ) collider.Model = model;
			collider.Enabled = model is not null;
		}
	}
}

/// <summary>The things of one layer of a map, so a map state can switch them together.</summary>
public sealed class MapLayer : Component
{
	[Property] public string Layer { get; set; }
	[Property] public List<GameObject> Members { get; set; } = new();

	public void Show( bool on )
	{
		foreach ( var member in Members )
			if ( member.IsValid() )
				member.Enabled = on;
	}
}

/// <summary>A map's settings: which of its named states it is in, and the look of its pieces.</summary>
public class MapControl : Component
{
	[Property] public List<string> StateNames { get; set; } = new();
	/// <summary>"state|1 or 0|layer"</summary>
	[Property] public List<string> Rows { get; set; } = new();
	/// <summary>"script|number|piece"</summary>
	[Property] public List<string> Scripts { get; set; } = new();
	/// <summary>"meta int|piece": pieces whose number the game reads from the save.</summary>
	[Property] public List<string> Bought { get; set; } = new();

	/// <summary>"layer|1 or 0": layers switched by hand, over everything else.</summary>
	[Property] public List<string> Overrides { get; set; } = new();
	/// <summary>Map scripts run by hand, in order.</summary>
	[Property] public List<string> Ran { get; set; } = new();
	/// <summary>The layers on show right now.</summary>
	[Property] public List<string> Shown { get; set; } = new();

	protected bool Ready;

	/// <summary>One of the map's named states (occupied, unoccupied and so on), or -1 for none.</summary>
	[Property, ClientEditable, Range( -1, 64 ), Step( 1 )]
	public int MapState
	{
		get;
		set
		{
			field = Math.Clamp( value, -1, Math.Max( -1, StateNames.Count - 1 ) );
			Changed();
		}
	} = -1;

	/// <summary>The name of that state. Typing another of the map's state names picks it.</summary>
	[Property, ClientEditable]
	public string MapStateName
	{
		get => MapState >= 0 && MapState < StateNames.Count ? StateNames[MapState] : "";
		set => MapState = StateNames.FindIndex( n => n.Equals( value, StringComparison.OrdinalIgnoreCase ) );
	}

	/// <summary>Every piece in one version, 0 to 7; -1 leaves each as scripted.</summary>
	[Property, ClientEditable, Range( -1, 7 ), Step( 1 )]
	public int AllPieces
	{
		get;
		set
		{
			field = value;
			Changed();
		}
	} = -1;

	/// <summary>Set to a layer's name to switch it.</summary>
	[Property]
	public string ToggleLayer
	{
		get => "";
		set
		{
			if ( string.IsNullOrEmpty( value ) ) return;
			bool on = !Shown.Contains( value );
			Overrides = Overrides.Where( o => !o.StartsWith( value + "|", StringComparison.OrdinalIgnoreCase ) ).Append( $"{value}|{(on ? 1 : 0)}" ).ToList();
			Changed();
		}
	}

	/// <summary>Set to a script's name to apply the piece versions it sets; empty forgets them all.</summary>
	[Property]
	public string RunScript
	{
		get => Ran.LastOrDefault() ?? "";
		set
		{
			Ran = string.IsNullOrEmpty( value ) ? new() : Ran.Where( r => r != value ).Append( value ).ToList();
			Changed();
		}
	}

	protected override void OnStart()
	{
		Ready = true;
		Apply();
	}

	protected void Changed()
	{
		if ( Ready ) Apply();
	}

	/// <summary>A state whose layers go with what else is chosen, or null.</summary>
	protected virtual string StageState => null;

	/// <summary>Layer choices of a subclass, over the states.</summary>
	protected virtual void Choose( Dictionary<string, bool> on ) { }

	void Apply()
	{
		var layers = Scene.GetAll<MapLayer>().ToList();
		var names = layers.Select( l => l.Layer ?? "" ).ToList();
		var on = names.Distinct( StringComparer.OrdinalIgnoreCase )
			.ToDictionary( n => n, n => LayerRules.ShownAtFirst( n, names ), StringComparer.OrdinalIgnoreCase );

		int stage = StageState is { } wanted ? StateNames.FindIndex( n => n.Equals( wanted, StringComparison.OrdinalIgnoreCase ) ) : -1;
		foreach ( var state in new[] { stage, MapState } )
		{
			if ( state < 0 ) continue;
			foreach ( var row in Rows )
			{
				var parts = row.Split( '|', 3 );
				if ( parts.Length == 3 && int.TryParse( parts[0], out var of ) && of == state ) LayerRules.Switch( on, parts[2], parts[1] == "1" );
			}
		}
		Choose( on );
		foreach ( var line in Overrides )
		{
			var parts = line.Split( '|', 2 );
			if ( parts.Length == 2 && on.ContainsKey( parts[0] ) ) on[parts[0]] = parts[1] == "1";
		}

		foreach ( var layer in layers )
			layer.Show( on.GetValueOrDefault( layer.Layer ?? "", true ) );
		Shown = on.Where( l => l.Value ).Select( l => l.Key ).ToList();

		var pieces = Scene.GetAllComponents<MapPiece>().ToList();
		foreach ( var piece in pieces ) piece.Version = AllPieces;
		if ( AllPieces < 0 ) Lay( pieces );
		foreach ( var script in Ran ) Run( pieces, script );
	}

	/// <summary>What is laid over the pieces as the map places them.</summary>
	protected virtual void Lay( List<MapPiece> pieces ) { }

	protected static void Set( List<MapPiece> pieces, string name, int version )
	{
		foreach ( var piece in pieces )
			if ( string.Equals( piece.PieceName, name, StringComparison.OrdinalIgnoreCase ) )
				piece.Version = version;
	}

	protected void Run( List<MapPiece> pieces, string script )
	{
		foreach ( var line in Scripts )
		{
			var parts = line.Split( '|', 3 );
			if ( parts.Length == 3 && parts[0].Equals( script, StringComparison.OrdinalIgnoreCase ) && int.TryParse( parts[1], out var version ) )
				Set( pieces, parts[2], version );
		}
	}

	protected void Buy( List<MapPiece> pieces, string meta, int level )
	{
		if ( level <= 0 ) return;
		foreach ( var line in Bought )
		{
			var parts = line.Split( '|', 2 );
			if ( parts.Length == 2 && parts[0].Equals( meta, StringComparison.OrdinalIgnoreCase ) ) Set( pieces, parts[1], level );
		}
	}
}

public enum TowerBuild { Broken, HeartReturned, Scaffolding, Repaired, JewelReturned }
public enum TowerMistress { None, FirstLevel1, FirstLevel2, SecondLevel1, SecondLevel2 }
public enum TowerQuarters { None, FirstMistress, FirstMistressFurnished, SecondMistress, SecondMistressFurnished }

/// <summary>The Overlord's tower, built up through the game by the scripts these settings replay.</summary>
public sealed class TowerControl : MapControl
{
	[Property, ClientEditable] public TowerBuild Tower { get; set { field = value; Changed(); } } = TowerBuild.Repaired;
	[Property, ClientEditable] public TowerMistress MistressRooms { get; set { field = value; Changed(); } }
	[Property, ClientEditable] public TowerQuarters PrivateQuarters { get; set { field = value; Changed(); } }
	[Property, ClientEditable] public bool AllUpgrades { get; set { field = value; Changed(); } }

	// Bought parts: 0 is not bought.
	[Property, ClientEditable, Range( 0, 7 ), Step( 1 )] public int Throne { get; set { field = value; Changed(); } }
	[Property, ClientEditable, Range( 0, 7 ), Step( 1 )] public int Buttresses { get; set { field = value; Changed(); } }
	[Property, ClientEditable, Range( 0, 7 ), Step( 1 )] public int Spire { get; set { field = value; Changed(); } }
	[Property, ClientEditable, Range( 0, 7 ), Step( 1 )] public int FireBowls { get; set { field = value; Changed(); } }
	[Property, ClientEditable, Range( 0, 7 ), Step( 1 )] public int Walkway { get; set { field = value; Changed(); } }
	[Property, ClientEditable, Range( 0, 7 ), Step( 1 )] public int WalkwayStatues { get; set { field = value; Changed(); } }
	[Property, ClientEditable, Range( 0, 7 ), Step( 1 )] public int ThroneStatues { get; set { field = value; Changed(); } }
	[Property, ClientEditable, Range( 0, 7 ), Step( 1 )] public int Spikes { get; set { field = value; Changed(); } }

	[Property, ClientEditable, Range( 0, 6 ), Step( 1 )] public int Banner { get; set { field = value; Changed(); } }
	[Property, ClientEditable, Range( 0, 7 ), Step( 1 )] public int TreasuryGold { get; set { field = value; Changed(); } }
	[Property, ClientEditable, Range( 0, 7 ), Step( 1 )] public int HealthPillar { get; set { field = value; Changed(); } }
	[Property, ClientEditable, Range( 0, 7 ), Step( 1 )] public int ManaPillar { get; set { field = value; Changed(); } }
	[Property, ClientEditable, Range( 0, 7 ), Step( 1 )] public int CommandPillar { get; set { field = value; Changed(); } }

	protected override string StageState => Tower switch
	{
		TowerBuild.Broken => "S00_Broken",
		TowerBuild.HeartReturned => "S01_Heart",
		TowerBuild.Scaffolding => "S02_Scaff",
		TowerBuild.JewelReturned => "Jewel",
		_ => "S03_Fixed"
	};

	protected override void Choose( Dictionary<string, bool> on )
	{
		if ( MistressRooms == TowerMistress.None ) return;
		bool second = MistressRooms is TowerMistress.SecondLevel1 or TowerMistress.SecondLevel2;
		LayerRules.Switch( on, "TO_MISTRESS1", !second );
		LayerRules.Switch( on, "TO_MISTRESS2", second );
	}

	protected override void Lay( List<MapPiece> pieces )
	{
		Run( pieces, Tower switch
		{
			TowerBuild.Broken => "_S00_Broken",
			TowerBuild.HeartReturned => "_S01_Heart",
			TowerBuild.Scaffolding => "_S02_Scaff",
			TowerBuild.JewelReturned => "_S04_Jewel",
			_ => "_S03_Fixed"
		} );
		if ( MistressRooms != TowerMistress.None )
			Run( pieces, MistressRooms switch
			{
				TowerMistress.FirstLevel1 => "_S03_M01_Lvl1",
				TowerMistress.FirstLevel2 => "_S03_M01_Lvl2",
				TowerMistress.SecondLevel1 => "_S03_M02_Lvl1",
				_ => "_S03_M02_Lvl2"
			} );
		if ( PrivateQuarters != TowerQuarters.None )
			Run( pieces, PrivateQuarters switch
			{
				TowerQuarters.FirstMistress => "_PQ_M01_Static",
				TowerQuarters.FirstMistressFurnished => "_PQ_M01_Bought",
				TowerQuarters.SecondMistress => "_PQ_M02_Static",
				_ => "_PQ_M02_Bought"
			} );
		if ( AllUpgrades ) Run( pieces, "_S03_All_Upgrades" );

		Buy( pieces, "Buy_Throne", Throne );
		Buy( pieces, "Buy_Butress", Buttresses ); // spelt so in the game
		Buy( pieces, "Buy_Spire", Spire );
		Buy( pieces, "Buy_FireBowl", FireBowls );
		Buy( pieces, "Buy_Walkway", Walkway );
		Buy( pieces, "Buy_Statue_Walkway", WalkwayStatues );
		Buy( pieces, "Buy_Statue_Throne", ThroneStatues );
		Buy( pieces, "Buy_Spikes", Spikes );

		if ( Banner > 0 ) Set( pieces, "THRONE_BANNER", Banner );
		if ( TreasuryGold > 0 ) Set( pieces, "VAULT", TreasuryGold );
		if ( HealthPillar > 0 ) Set( pieces, "HEALTH_PILLAR", HealthPillar );
		if ( ManaPillar > 0 ) Set( pieces, "MANA_PILLAR", ManaPillar );
		if ( CommandPillar > 0 ) Set( pieces, "COMMAND_PILLAR", CommandPillar );
	}
}
