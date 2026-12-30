namespace Unity.OuterWilds;

public sealed class Mount : GameMount
{
	public override string Ident => "outerwilds";
	public override string Title => "Outer Wilds";
	public override long? SteamAppId => 753640;
	protected override string DataFolder => "OuterWilds_Data";

	readonly HashSet<string> added = [];
	readonly Dictionary<string, int> titles = new( StringComparer.OrdinalIgnoreCase );

	/// <summary>
	/// Scenes only hold small stand-ins. The real textures and the meshes of the characters are streamed from bundles.
	/// </summary>
	internal override IEnumerable<string> BundleFiles( BaseFileSystem files )
	{
		string root = $"{DataFolder}/StreamingAssets";
		ReadMeshTable( files, $"{root}/StreamingAssetsTable.json" );
		foreach ( var path in files.FindFile( root, "*", true ).Order( StringComparer.OrdinalIgnoreCase ) )
		{
			// Every bundle of the table holds meshes: batched renderers, detail patches and decals among them.
			bool meshes = MeshTable.ContainsKey( path ) || path.Contains( "/meshes/", StringComparison.OrdinalIgnoreCase );
			bool other = path.Contains( "/textures/", StringComparison.OrdinalIgnoreCase ) || path.Contains( "/audio/", StringComparison.OrdinalIgnoreCase );
			if ( !meshes && !other ) continue;
			// The memories of the Ash Twin Project, hundreds of megabytes each, aren't needed here.
			if ( path.StartsWith( "invisibleplanet/", StringComparison.OrdinalIgnoreCase ) ) continue;
			List<string> serialized;
			try
			{
				serialized = Data.AddBundle( files, $"{root}/{path}" ).ToList();
				if ( meshes ) foreach ( var file in serialized ) RegisterMeshes( file );
			}
			catch ( Exception e )
			{
				Log.Warning( $"Skipping bundle {path}: {e.Message}" );
				continue;
			}
			foreach ( var file in serialized ) yield return file;
		}
	}

	internal override void OnMounted()
	{
		ShipData.FindSounds( this );
		EntityData.Sounds.Clear();
		foreach ( var name in EntityData.SoundNames )
		{
			if ( FindSound( name ) is { } sound ) EntityData.Sounds[name] = sound;
			else Log.Warning( $"[entities] missing sound: {name}" );
		}
		if ( EntityData.Sounds.Count < EntityData.SoundNames.Length )
		{
			string[] words = ["candle", "totem", "grapple", "mallow", "puff"];
			foreach ( var path in SoundPaths.Where( p => words.Any( w => p.Contains( w, StringComparison.OrdinalIgnoreCase ) ) ) )
				Log.Info( $"[entities] has sound: {path}" );
			Log.Info( $"[entities] {SoundPaths.Count()} sounds listed in all" );
		}
		ArtifactData.Sounds.Clear();
		foreach ( var name in ArtifactData.SoundNames )
		{
			if ( FindSound( $"Artifact {name}" ) is { } sound ) ArtifactData.Sounds[name] = sound;
			else Log.Warning( $"[ghostbird] missing sound: Artifact {name}" );
		}
		if ( ArtifactData.Nodes.Count == 0 ) Log.Warning( "[ghostbird] no Props_IP_Artifact found, so there is no artifact." );

		GhostbirdVoices.Paths.Clear();
		foreach ( var (voice, names) in GhostbirdVoices.Names )
		{
			var found = names.Select( FindSound ).Where( p => p is not null ).ToArray();
			if ( found.Length > 0 ) GhostbirdVoices.Paths[voice] = found;
			foreach ( var name in names.Where( n => FindSound( n ) is null ) ) Log.Warning( $"[ghostbird] missing sound: {name}" );
		}
		if ( GhostbirdVoices.Paths.Count < GhostbirdVoices.Names.Count )
			foreach ( var path in SoundPaths.Where( p => p.Contains( "ghost", StringComparison.OrdinalIgnoreCase ) ) )
				Log.Info( $"[ghostbird] has sound: {path}" );
	}

	internal override bool IsAttachPoint( string name ) =>
		new[] { "LiftHoldTarget", "HandAttachL", "HandAttachR" }.Any( end => name.EndsWith( end, StringComparison.OrdinalIgnoreCase ) );

	internal override bool IsHeldProp( SceneNode node )
	{
		for ( ; node is not null; node = node.Parent )
			if ( node.Name == "Props_IP_Artifact" ) return true;
		return false;
	}

	/// <summary>Reads the artifact out of a ghostbird's prefab, the first time there is one with it.</summary>
	void FindArtifact( MountContext context, ObjectRef obj )
	{
		if ( ArtifactData.Nodes.Count > 0 ) return;
		var character = SceneNode.Read( obj );
		var top = character;
		while ( top.Parent is { } above && above.Name.Contains( "ghostbird", StringComparison.OrdinalIgnoreCase ) ) top = above;

		static SceneNode Find( SceneNode node ) => node.Name == "Props_IP_Artifact" ? node : node.Children.Select( Find ).FirstOrDefault( n => n is not null );
		if ( Find( top )?.Parent is not { } lantern || !System.Numerics.Matrix4x4.Invert( character.World, out var inverse ) ) return;

		(lantern.World * inverse).TryDecompose( out var stance );
		ArtifactData.Orientation = stance.Rotation;
		lantern.World.TryDecompose( out var size );

		// Depth first, so that parents come before their children. The context can't go into a local function.
		var waiting = new Stack<(SceneNode Node, int Parent)>();
		foreach ( var child in lantern.Children )
			if ( child.Name is "Props_IP_Artifact" or "Spotlight_Lantern" or "PointLight_Lantern" ) waiting.Push( (child, -1) );
		while ( waiting.TryPop( out var next ) )
		{
			var (node, parent) = next;
			node.Local.TryDecompose( out var local );
			// The rig stands on its own, so what hangs from its root takes the lantern's scale.
			if ( parent < 0 ) (local.Position, local.Scale) = (local.Position * size.Scale, local.Scale * size.Scale);
			string model = null;
			if ( ModelSource.PartsOf( this, node ).Any() )
			{
				var part = new ArtifactPartLoader( node.Object );
				context.Add( ResourceType.Model, $"artifact/{ArtifactData.Nodes.Count}.vmdl", part );
				model = part.Path;
			}
			int index = ArtifactData.Nodes.Count;
			ArtifactData.Nodes.Add( new( node.Name, parent, local, model ) );
			if ( node.Name == "Spotlight_Lantern" && node.Component( ClassId.Light ) is { IsNull: false } light )
			{
				var data = LightData.Read( light );
				(ArtifactData.SpotAngle, ArtifactData.InnerSpotAngle, ArtifactData.SpotColor) = (data.SpotAngle, data.InnerSpotAngle, data.Color);
			}
			foreach ( var child in node.Children )
				if ( child.IsActive || child.Name is "Spotlight_Lantern" or "PointLight_Lantern" ) waiting.Push( (child, index) );
		}

		var weapon = new ArtifactPrefab();
		weapon.Tags.Add( "weapon" );
		context.Add( ResourceType.PrefabFile, "entities/weapons/artifact", weapon );
		Log.Info( $"[ghostbird] artifact: {lantern}, {ArtifactData.Nodes.Count} objects, focused cone {ArtifactData.SpotAngle:0} degrees" );
	}

	internal override void OnAnimation( string name, AnimationData clip )
	{
		if ( !name.Contains( "ghostbird", StringComparison.OrdinalIgnoreCase ) || clip.Events.Count == 0 ) return;
		var events = clip.Events.Select( e => new GhostbirdEvents.Entry( e.Time, e.Function, SoundOf( e.Object, e.Data ) ) ).ToArray();
		if ( !GhostbirdEvents.Clips.TryAdd( name, events ) ) return;
		for ( int i = 0; i < events.Length; i++ )
		{
			var e = clip.Events[i];
			Log.Info( $"[ghostbird] event {name} @ {e.Time:0.00}s {e.Function}( \"{e.Data}\", {e.Number}, {e.Integer} ) sound: {events[i].Sound ?? "none"}" );
		}
	}

	// The game lights in real time everywhere but the ship, whatever its lights are marked.
	internal override bool LightsAreLive => true;

	internal override bool PlaceEntity( SceneNode node ) => EntityData.Place( node );

	/// <summary>An ordinary ghostbird, to borrow animations from.</summary>
	ObjectRef donor;

	/// <summary>The prisoner's own controller has no death, so it dies the way the others do.</summary>
	internal override IEnumerable<AnimationData> MoreClips( SceneNode character )
	{
		if ( donor.IsNull || !IsPrisoner( character.ToString() ) ) return [];
		return CharacterBuilder.Clips( SceneNode.Read( donor ), true )
			.Where( c => c.Name.Contains( "Death", StringComparison.OrdinalIgnoreCase ) ).Select( c => c.Clip );
	}

	internal static bool IsPrisoner( string name ) => name?.Contains( "prisoner", StringComparison.OrdinalIgnoreCase ) == true;

	internal override void AddExtras( MountContext context )
	{
		EntityData.Register( this, context );
		SolarSystem.Register( this, context );
	}

	sealed class MeshList
	{
		public sealed class Bundle
		{
			public string assetBundleName { get; set; }
			public string[] meshNamesByID { get; set; }
		}

		public Bundle[] assetBundles { get; set; }
	}

	void ReadMeshTable( BaseFileSystem files, string path )
	{
		MeshTable.Clear();
		if ( !files.FileExists( path ) )
		{
			Log.Warning( "No StreamingAssetsTable.json, so streamed meshes will be missing." );
			return;
		}
		foreach ( var bundle in Json.Deserialize<MeshList>( files.ReadAllText( path ).TrimStart( '\uFEFF' ) ).assetBundles )
			if ( bundle.meshNamesByID is { Length: > 0 } ) MeshTable[bundle.assetBundleName] = bundle.meshNamesByID;
	}

	/// <summary>The dream world's simulation is a second copy laid over it, which isn't wanted.</summary>
	internal override bool IsUnwanted( SceneNode node ) => node.Name.Contains( "IP_SIM", StringComparison.OrdinalIgnoreCase );

	/// <summary>Every ghostbird in the game becomes an NPC, named after the prefab it comes from.</summary>
	internal override void OnModel( MountContext context, ObjectRef obj, string name, string parent, ModelLoader loader )
	{
		bool prisoner = IsPrisoner( name ) || IsPrisoner( parent );
		if ( !loader.IsCharacter || !prisoner && !name.Contains( "ghostbird", StringComparison.OrdinalIgnoreCase ) ) return;
		if ( !prisoner && donor.IsNull ) donor = obj;
		FindArtifact( context, obj );
		if ( !added.Add( loader.Path ) ) return;
		var title = Pretty( parent?.Contains( "ghostbird", StringComparison.OrdinalIgnoreCase ) == true || IsPrisoner( parent ) ? parent : name );
		int number = titles[title] = titles.GetValueOrDefault( title ) + 1;
		if ( number > 1 ) title = $"{title} {number}";
		var prefab = new GhostbirdPrefab( loader.Path, title );
		prefab.Tags.Add( "npc" );
		context.Add( ResourceType.PrefabFile, $"entities/npcs/{new string( title.ToLowerInvariant().Select( c => char.IsLetterOrDigit( c ) ? c : '_' ).ToArray() )}", prefab );
	}

	/// <summary>"Prefab_IP_GhostBird_Proxy" as "IP GhostBird Proxy".</summary>
	static string Pretty( string name )
	{
		if ( name.StartsWith( "Prefab_", StringComparison.OrdinalIgnoreCase ) ) name = name["Prefab_".Length..];
		return name.Replace( '_', ' ' ).Trim();
	}

	protected override void Shutdown()
	{
		added.Clear();
		donor = default;
		ArtifactData.Clear();
		EntityData.Clear();
		ShipData.Clear();
		GhostbirdEvents.Clips.Clear();
		GhostbirdVoices.Paths.Clear();
		titles.Clear();
		base.Shutdown();
	}
}

/// <summary>The animation events of the ghostbirds' clips, by the clip's name.</summary>
internal static class GhostbirdEvents
{
	public readonly record struct Entry( float Time, string Function, string Sound );

	public static readonly Dictionary<string, Entry[]> Clips = [];
}

/// <summary>What a ghostbird says, and the game's sounds for it.</summary>
internal static class GhostbirdVoices
{
	static string[] Numbered( string name, params int[] numbers ) => numbers.Select( n => $"{name} {n}" ).ToArray();

	public static readonly Dictionary<Voice, string[]> Names = new()
	{
		[Voice.Chase] = Numbered( "Ghost Begin Chase Grunt", 1, 2 ),
		[Voice.Stalk] = Numbered( "Ghost Begin Stalk Grunt", 1, 2 ),
		[Voice.Grab] = Numbered( "Ghost Grab Player", 1, 2 ),
		[Voice.Snap] = ["Ghost Neck Snap"],
		[Voice.Shout] = Numbered( "Ghost Shout", 4, 6, 7 ),
		[Voice.Death] = Numbered( "Ghost Individual Death", 3, 4 ),
		// The game's own spelling.
		[Voice.Investigate] = ["Ghost Investiagation Grunt", "Ghost Investiagation Grunt 2"],
		[Voice.Fail] = ["Ghost Identify Fail"],
		[Voice.Peek] = [.. Numbered( "Ghost Grunt", 1, 3, 4, 5, 8 ), "Ghost Grunt 2_SmoothFade"],
		[Voice.Search] = Numbered( "Ghost Idle Search", 1, 3, 4, 5 )
	};

	/// <summary>The ones the game has, filled in when it is mounted.</summary>
	public static readonly Dictionary<Voice, string[]> Paths = [];
}
