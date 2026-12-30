namespace OverlordMount;

public abstract partial class OverlordBaseMount
{
	readonly Dictionary<string, string> sounds = new( StringComparer.OrdinalIgnoreCase );
	/// <summary>Minion voice lines as "tag|sound", picked out of the voice packs by the name of the line.</summary>
	readonly List<string> minionVoice = new();

	/// <summary>What a line is said for, by its name without the number.</summary>
	static readonly (string Tag, string[] Lines)[] VoiceTags =
	{
		("attack", ["Attack", "Kill", "KillKill", "KillThemAll", "Destroy", "Smash_It"]),
		("hurt", ["ItHurts", "Ouch", "Ow", "HelpMe", "Help", "Goblin_Burn", "BurnBurn", "Burn"]),
		("die", ["Nooo", "PoorMe", "WhyMe"]),
		("charge", ["Charge", "ForTheMaster", "For_The_Masta", "ForTheOverlord", "For_The_Overlord", "ForMe", "For_Me"]),
		("recall", ["ComingBack", "Yes", "YesMasta", "Okay", "OnIt", "Regroup"])
	};
	readonly Dictionary<uint, (Asset Asset, string Name)> actions = new();
	readonly Dictionary<uint, string> effects = new();
	readonly Dictionary<Asset, List<Link>> links = new();
	List<(float Left, float Top, float Right, float Bottom)> particleCells;
	Asset particleSheet;

	/// <summary>Sound records of every pack, minion voices among them, and the loose spoken lines.</summary>
	void AddSounds( MountContext context )
	{
		foreach ( var pack in Library.Packs )
			foreach ( var asset in pack.Assets.Where( a => a.Kind == AssetKind.Sound ) )
			{
				var path = Unique( $"{Clean( pack.Path )}/sound/{Clean( asset.Name )}_{Clean( asset.Chunk )}" );
				sounds.TryAdd( asset.Chunk, $"mount://{Ident}/{path}.vsnd" );
				if ( asset.Chunk.Contains( "MINIONVOICE", StringComparison.OrdinalIgnoreCase ) )
				{
					var line = asset.Name.TrimEnd( '0', '1', '2', '3', '4', '5', '6', '7', '8', '9', '_', '-' );
					foreach ( var (tag, lines) in VoiceTags )
						if ( lines.Contains( line, StringComparer.OrdinalIgnoreCase ) )
							minionVoice.Add( $"{tag}|mount://{Ident}/{path}.vsnd" );
				}
				context.Add( ResourceType.Sound, $"{path}.vsnd", new SoundLoader( () => Audio.Stored( asset ) ) );
			}
		foreach ( var file in files.FindFile( "/", "*.mp3", true ).Select( p => p.Replace( '\\', '/' ).Trim( '/' ) ) )
		{
			var path = Unique( $"speech/{Clean( file[..^4] )}" );
			context.Add( ResourceType.Sound, $"{path}.vsnd", new SoundLoader( () =>
			{
				using var stream = OpenRead( file );
				var data = new byte[stream.Length];
				stream.ReadExactly( data );
				return data;
			} ) );
		}

		// Sound actions: what templates and the game's own events name.
		foreach ( var pack in Library.Packs )
			foreach ( var asset in pack.Objects.Where( a => a.Flag == Actions.ActionFlag ) )
			{
				var path = Unique( $"actions/{Clean( asset.Name )}_{Clean( asset.Chunk )}" );
				context.Add( ResourceType.GameResource, $"{path}.sound", new ActionLoader( asset ) );
				if ( IdOf( asset ) is { } id ) actions.TryAdd( id, (asset, asset.Name) );
			}
	}

	void AddEffects( MountContext context )
	{
		particleCells = null;
		particleSheet = Library.Packs.SelectMany( p => p.Assets ).FirstOrDefault( a => a.Kind == AssetKind.Texture && a.Chunk.Equals( "[PARTICLES]TX\\0", StringComparison.OrdinalIgnoreCase ) );
		foreach ( var pack in Library.Packs )
			foreach ( var asset in pack.Objects.Where( a => a.Flag == Actions.EffectFlag ) )
			{
				var path = Unique( $"effects/{Clean( asset.Name )}_{Clean( asset.Chunk )}" );
				context.Add( ResourceType.PrefabFile, $"{path}.prefab", new EffectPrefab( asset ) );
				if ( IdOf( asset ) is { } id ) effects.TryAdd( id, $"mount://{Ident}/{path}.prefab" );
			}
	}

	static uint? IdOf( Asset asset )
	{
		try
		{
			var (s, f) = Pack.Load( asset );
			return f.Find( 22 ) is { Size: 4 } id ? (uint)s.Int( id ) : null;
		}
		catch ( Exception ) { return null; }
	}

	internal SoundEvent SoundEventFor( SoundAction action )
	{
		var waves = new List<SoundFile>();
		foreach ( var step in action.Events )
			if ( sounds.TryGetValue( step.Chunk, out var path ) && SoundFile.Load( path ) is { } wave )
				waves.Add( wave );
		var first = action.Events.FirstOrDefault();
		var result = new SoundEvent { Sounds = waves, Volume = first?.Volume > 0 ? first.Volume : 1 };
		if ( first is { MaxDistance: > 0 } ) result.Distance = first.MaxDistance * ModelLoader.Scale;
		return result;
	}

	internal List<Link> LinksOf( Asset template )
	{
		lock ( links )
		{
			if ( links.TryGetValue( template, out var found ) ) return found;
			try { found = Actions.Links( template ); }
			catch ( Exception ) { found = new(); }
			return links[template] = found;
		}
	}

	internal string EffectPath( uint id ) => effects.GetValueOrDefault( id );

	/// <summary>The sounds of the actions a template names, as "action name|sound file".</summary>
	internal IEnumerable<string> VoiceOf( Asset template )
	{
		if ( template is null ) yield break;
		foreach ( var link in LinksOf( template ).Where( l => l.Sound && actions.ContainsKey( l.Id ) ) )
		{
			var (asset, name) = actions[link.Id];
			SoundAction action;
			try { action = Actions.Action( asset ); }
			catch ( Exception ) { continue; }
			foreach ( var step in action.Events )
				if ( sounds.TryGetValue( step.Chunk, out var path ) )
					yield return $"{name}|{path}";
		}
	}

	internal List<string> MinionVoice => minionVoice;

	internal (Texture Picture, bool Found) ParticlePicture( int cell )
	{
		if ( particleSheet is null ) return (null, false);
		lock ( textures )
		{
			particleCells ??= Actions.ParticleCells( Library );
			if ( cell < 0 || cell >= particleCells.Count ) return (null, false);
			var c = particleCells[cell];
			var sheet = Formats.Surface.Texture( particleSheet );
			int left = Math.Clamp( (int)(c.Left * sheet.Width), 0, sheet.Width - 1 ), top = Math.Clamp( (int)(c.Top * sheet.Height), 0, sheet.Height - 1 );
			int width = Math.Clamp( (int)MathF.Ceiling( c.Right * sheet.Width ) - left, 1, sheet.Width - left );
			int height = Math.Clamp( (int)MathF.Ceiling( c.Bottom * sheet.Height ) - top, 1, sheet.Height - top );
			var data = new byte[width * height * 4];
			for ( int y = 0; y < height; y++ )
				Array.Copy( sheet.Rgba, ((top + y) * sheet.Width + left) * 4, data, y * width * 4, width * 4 );
			return (Texture.Create( width, height ).WithName( $"mount://{Ident}/particles/{cell}.vtex" ).WithData( data ).WithMips().Finish(), true);
		}
	}
}
