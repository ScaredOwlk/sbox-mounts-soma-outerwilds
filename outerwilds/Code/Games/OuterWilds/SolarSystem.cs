namespace Unity;

/// <summary>The bodies of the solar system, each as a map of its own.</summary>
internal static class SolarSystem
{
	static readonly (string File, string Title, string[] Roots)[] bodies =
	[
		("sun_station", "Sun Station", ["SunStation_Body"]),
		("focal_body", "Focal Body", ["FocalBody"]),
		("timber_hearth", "Timber Hearth", ["TimberHearth_Body"]),
		("brittle_hollow", "Brittle Hollow", ["BrittleHollow_Body"]),
		("stranger", "The Stranger", ["RingWorld_Body", "StaticRing_Body"])
	];

	static readonly string[] sectors = ["Sector_DreamZone_1", "Sector_DreamZone_2", "Sector_DreamZone_3", "Sector_DreamZone_4", "Sector_Underground"];

	public static void Register( GameMount mount, MountContext context )
	{
		var settings = mount.Data.File( "globalgamemanagers" ).All( ClassId.BuildSettings ).First().Open();
		var scenes = settings.Array( settings.String );
		int index = Array.FindIndex( scenes, s => System.IO.Path.GetFileNameWithoutExtension( s ) == "SolarSystem" );
		if ( index < 0 || mount.Data.File( $"level{index}" ) is not { } level )
		{
			Log.Warning( "[maps] no SolarSystem level" );
			return;
		}

		foreach ( var (file, title, roots) in bodies )
			context.Add( ResourceType.Scene, $"maps/parts/{file}", new MapLoader( level, title, new LevelPart( roots ) ) );
		for ( int i = 0; i < sectors.Length; i++ )
		{
			var title = i < 4 ? $"Dream World {i + 1}" : "Dream World Underground";
			var part = new LevelPart( ["DreamWorld_Body"], sectors[i], sectors );
			context.Add( ResourceType.Scene, $"maps/parts/{title.ToLowerInvariant().Replace( ' ', '_' )}", new MapLoader( level, title, part ) );
		}
	}
}
