using System;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using NQuat = System.Numerics.Quaternion;
using NVec3 = System.Numerics.Vector3;

namespace Soma.Maps;

// The ambient audio a map asks for, read from its .hpm_Area soundscapes and its .hps script.
// No s&box types in here, so it can be tested on its own.

/// <summary>A looping or one-shot sound the script places on a named object.</summary>
sealed class SomaAmbientCall
{
	public string Event, Entity;
	public float FadeIn;
	public bool Loop;
}

/// <summary>A timer function such as Timer_PlayNeighbourCeilingSound: some ambient sounds, then more timers.</summary>
sealed class SomaAmbientTimer
{
	public string Function;
	public List<SomaAmbientCall> Calls = [];
	public List<(string Function, float Min, float Max)> Next = [];
}

/// <summary>An AreaType="Soundscape" box: a background bed plus the placed sounds that only play inside it.</summary>
sealed class SomaSoundscape
{
	public string Name;
	public NVec3 Center, Size; // HPL space, Size is the full box
	public NQuat Rotation;
	public int Priority;
	public string Background;
	public float BackgroundVolume = 1f, FadeIn = 0.25f, FadeOut = 2f;
	public List<string> InNames = [], OutNames = [];
	public float SoundFadeIn = 1f, SoundFadeOut = 1f;

	/// <summary>Point is in HPL space (metres, Y up).</summary>
	public bool Contains( NVec3 p )
	{
		var local = NVec3.Transform( p - Center, NQuat.Inverse( Rotation ) );
		var h = Size * 0.5f;
		return MathF.Abs( local.X ) <= h.X && MathF.Abs( local.Y ) <= h.Y && MathF.Abs( local.Z ) <= h.Z;
	}

	public static SomaSoundscape From( SomaMapObject o )
	{
		static List<string> Names( string s ) => (s ?? "").Split( ',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries ).ToList();
		string V( string k ) => o.Vars.TryGetValue( k, out var v ) ? v : "";
		float F( string k, float d ) => SomaMap.ParseFloat( V( k ), d );

		return new SomaSoundscape
		{
			Name = o.Name,
			Center = o.Position,
			Size = o.Scale,
			Rotation = SomaSpace.HplRotation( o.Rotation ),
			Priority = (int)F( "Prio", 0 ),
			Background = V( "BG_Sound" ).Trim(),
			BackgroundVolume = F( "BG_Volume", 1f ),
			FadeIn = MathF.Max( 0.05f, F( "BG_FadeInTime", 0.25f ) ),
			FadeOut = MathF.Max( 0.05f, F( "BG_FadeOutTime", 2f ) ),
			InNames = Names( V( "SoundEnt_InNames" ) ),
			OutNames = Names( V( "SoundEnt_OutNames" ) ),
			SoundFadeIn = MathF.Max( 0.05f, F( "SoundEnt_FadeInTime", 1f ) ),
			SoundFadeOut = MathF.Max( 0.05f, F( "SoundEnt_FadeOutTime", 1f ) ),
		};
	}
}

sealed class SomaMapAmbience
{
	/// <summary>Looped sounds OnStart always creates (a window, a hum).</summary>
	public List<SomaAmbientCall> Spots { get; } = [];
	public Dictionary<string, SomaAmbientTimer> Timers { get; } = new( StringComparer.OrdinalIgnoreCase );
	/// <summary>Timers that start the ambient chains, with their first delay.</summary>
	public List<(string Function, float Min, float Max)> Roots { get; } = [];

	static readonly Regex FunctionStart = new( @"\bvoid\s+(\w+)\s*\(([^)]*)\)\s*\{", RegexOptions.Compiled );
	static readonly Regex CreateCall = new(
		@"Sound_CreateAtEntity\s*\(\s*""[^""]*""\s*,\s*""([^""]*)""\s*,\s*""([^""]*)""\s*(?:,\s*([^,)]+))?(?:,\s*([^,)]+))?(?:,\s*([^,)]+))?\s*\)",
		RegexOptions.Compiled );
	static readonly Regex TimerCall = new(
		@"Map_AddTimer\s*\(\s*""[^""]*""\s*,\s*(?:cMath_RandRectf\s*\(\s*([\d.]+)f?\s*,\s*([\d.]+)f?\s*\)|([\d.]+)f?)\s*,\s*""(\w+)""\s*\)",
		RegexOptions.Compiled );

	public static SomaMapAmbience Read( string script )
	{
		var result = new SomaMapAmbience();
		if ( string.IsNullOrEmpty( script ) ) return result;

		script = StripComments( script );

		var functions = new List<(string Name, string Args, string Body)>();
		foreach ( Match m in FunctionStart.Matches( script ) )
		{
			var open = m.Index + m.Length - 1;
			var close = MatchingBrace( script, open );
			if ( close < 0 ) continue;
			functions.Add( (m.Groups[1].Value, m.Groups[2].Value, script[(open + 1)..close]) );
		}

		foreach ( var f in functions )
		{
			if ( f.Name == "OnStart" )
			{
				foreach ( var call in Calls( TopLevel( f.Body ) ).Where( c => c.Loop ) )
					result.Spots.Add( call );
				continue;
			}

			// Only the map's own ambience ("<project>/amb/...") is treated as scheduled background; anything else is story.
			if ( !f.Args.Contains( "asTimer", StringComparison.Ordinal ) ) continue;
			var calls = Calls( TopLevel( f.Body ) ).Where( c => c.Event.Contains( "/amb/", StringComparison.OrdinalIgnoreCase )
				&& !IsPlayer( c.Entity ) ).ToList();
			if ( calls.Count == 0 ) continue;

			var timer = new SomaAmbientTimer { Function = f.Name, Calls = calls };
			foreach ( Match t in TimerCall.Matches( TopLevel( f.Body ) ) )
				timer.Next.Add( Delay( t ) );
			result.Timers[f.Name] = timer;
		}

		// Roots: a timer started from anywhere else that points at one of those functions.
		foreach ( var f in functions )
		{
			if ( result.Timers.ContainsKey( f.Name ) ) continue;
			foreach ( Match t in TimerCall.Matches( f.Body ) )
			{
				var d = Delay( t );
				if ( result.Timers.ContainsKey( d.Function ) && result.Roots.All( r => r.Function != d.Function ) )
					result.Roots.Add( d );
			}
		}

		return result;
	}

	static bool IsPlayer( string entity ) => entity.Equals( "Player", StringComparison.OrdinalIgnoreCase );

	static (string Function, float Min, float Max) Delay( Match t )
	{
		float P( string s ) => float.Parse( s, CultureInfo.InvariantCulture );
		var fn = t.Groups[4].Value;
		return t.Groups[3].Success ? (fn, P( t.Groups[3].Value ), P( t.Groups[3].Value )) : (fn, P( t.Groups[1].Value ), P( t.Groups[2].Value ));
	}

	static IEnumerable<SomaAmbientCall> Calls( string body )
	{
		foreach ( Match m in CreateCall.Matches( body ) )
		{
			float fade = 0;
			if ( m.Groups[3].Success ) float.TryParse( m.Groups[3].Value.Trim().TrimEnd( 'f' ), NumberStyles.Float, CultureInfo.InvariantCulture, out fade );
			yield return new SomaAmbientCall
			{
				Event = m.Groups[1].Value.Replace( ".snt", "" ),
				Entity = m.Groups[2].Value,
				FadeIn = fade,
				Loop = m.Groups[4].Success && m.Groups[4].Value.Trim() == "true",
			};
		}
	}

	/// <summary>The statements directly in a function body, with nested blocks (if, loops) blanked out.</summary>
	static string TopLevel( string body )
	{
		var sb = new StringBuilder( body.Length );
		var depth = 0;
		for ( var i = 0; i < body.Length; i++ )
		{
			var c = body[i];
			if ( c == '"' )
			{
				var end = body.IndexOf( '"', i + 1 );
				if ( end < 0 ) end = body.Length - 1;
				if ( depth == 0 ) sb.Append( body, i, end - i + 1 );
				i = end;
				continue;
			}
			if ( c == '{' ) { depth++; continue; }
			if ( c == '}' ) { depth--; continue; }
			if ( depth == 0 ) sb.Append( c );
		}
		return sb.ToString();
	}

	static int MatchingBrace( string s, int open )
	{
		var depth = 0;
		for ( var i = open; i < s.Length; i++ )
		{
			if ( s[i] == '"' ) { i = s.IndexOf( '"', i + 1 ); if ( i < 0 ) return -1; continue; }
			if ( s[i] == '{' ) depth++;
			else if ( s[i] == '}' && --depth == 0 ) return i;
		}
		return -1;
	}

	static string StripComments( string s )
	{
		var sb = new StringBuilder( s.Length );
		for ( var i = 0; i < s.Length; i++ )
		{
			if ( s[i] == '"' )
			{
				var end = s.IndexOf( '"', i + 1 );
				if ( end < 0 ) end = s.Length - 1;
				sb.Append( s, i, end - i + 1 );
				i = end;
			}
			else if ( s[i] == '/' && i + 1 < s.Length && s[i + 1] == '/' )
			{
				var end = s.IndexOf( '\n', i );
				if ( end < 0 ) break;
				i = end - 1;
			}
			else if ( s[i] == '/' && i + 1 < s.Length && s[i + 1] == '*' )
			{
				var end = s.IndexOf( "*/", i + 2, StringComparison.Ordinal );
				if ( end < 0 ) break;
				i = end + 1;
			}
			else sb.Append( s[i] );
		}
		return sb.ToString();
	}
}
