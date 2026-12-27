using System;
using System.Globalization;

namespace Soma;

sealed record SomaWave( string File, string Bank );

sealed class SomaSoundEventDef
{
	public List<SomaWave> Waves { get; } = [];
	public float Volume = 1f;
	public float MaxDistance; // metres, 0 if the project doesn't say
}

/// <summary>
/// An FMOD Designer project (.fdp, XML). SOMA ships these next to the banks, and they say which
/// waveforms each event such as "NPC_Creatures/Vocalisations/InWorld/Robothead/giggle" plays.
/// </summary>
sealed class SomaFdp
{
	/// <summary>Keyed by group path and event name, without the project name.</summary>
	public Dictionary<string, SomaSoundEventDef> Events { get; } = new( StringComparer.OrdinalIgnoreCase );

	public SomaFdp( Stream stream )
	{
		var doc = XEl.Parse( stream );

		var soundDefs = new Dictionary<string, List<SomaWave>>( StringComparer.OrdinalIgnoreCase );
		var shortNames = new Dictionary<string, List<SomaWave>>( StringComparer.OrdinalIgnoreCase );

		foreach ( var def in doc.Descendants().Where( e => e.Name == "sounddef" ) )
		{
			var name = Child( def, "name" )?.Trim( '/' );
			if ( string.IsNullOrEmpty( name ) ) continue;

			var waves = new List<SomaWave>();
			foreach ( var wave in def.Descendants().Where( e => e.Name == "waveform" ) )
			{
				var file = Child( wave, "filename" );
				if ( !string.IsNullOrEmpty( file ) )
					waves.Add( new SomaWave( file.Replace( '\\', '/' ), Child( wave, "soundbankname" ) ?? "" ) );
			}
			if ( waves.Count == 0 ) continue;

			soundDefs[name] = waves;
			shortNames.TryAdd( name[(name.LastIndexOf( '/' ) + 1)..], waves );
		}

		foreach ( var ev in doc.Descendants().Where( e => e.Name is "event" or "simpleevent" ) )
		{
			var name = Child( ev, "name" );
			if ( string.IsNullOrEmpty( name ) ) continue;

			var path = name;
			for ( var p = ev.Parent; p != null; p = p.Parent )
				if ( p.Name == "eventgroup" && Child( p, "name" ) is { Length: > 0 } group )
					path = group + "/" + path;

			var result = new SomaSoundEventDef();

			// Any <name> below the event that refers to a sound definition.
			foreach ( var reference in ev.Descendants().Where( e => e.Name is "name" or "sounddefname" ) )
			{
				var key = reference.Value.Trim().Trim( '/' );
				if ( key.Length == 0 || reference.Parent == ev ) continue;
				if ( !soundDefs.TryGetValue( key, out var waves ) && !shortNames.TryGetValue( key[(key.LastIndexOf( '/' ) + 1)..], out waves ) )
					continue;

				result.Waves.AddRange( waves.Where( w => !result.Waves.Contains( w ) ) );
			}

			if ( Number( ev, "volume_db" ) is { } db ) result.Volume = Math.Clamp( MathF.Pow( 10f, db / 20f ), 0f, 1f );
			if ( Number( ev, "maxdistance" ) is { } max ) result.MaxDistance = max;

			if ( result.Waves.Count > 0 ) Events[path] = result;
		}
	}

	static string Child( XEl e, string name ) => e.Elements().FirstOrDefault( c => c.Name == name )?.Value.Trim();

	static float? Number( XEl e, string name ) =>
		float.TryParse( Child( e, name ), NumberStyles.Float, CultureInfo.InvariantCulture, out var v ) ? v : null;
}
