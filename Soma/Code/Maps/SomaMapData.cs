using System;
using System.Globalization;
using NQuat = System.Numerics.Quaternion;
using NVec3 = System.Numerics.Vector3;

namespace Soma.Maps;

// Reads an HPL3 map. No s&box types in here, so it can be tested on its own.
//
// A map is "name.hpm" (global settings) plus one XML file per object kind: "name.hpm_Light",
// "name.hpm_Entity" and so on. Each of those is split into one <Section> per level designer, and
// every section has its own FileIndex table, so indices only mean something inside their section.

/// <summary>One placed thing: a light, an entity, a plane, a decal ...</summary>
sealed class SomaMapObject
{
	public string Kind; // the element name: Entity, StaticObject, PointLight, Area ...
	public string Name = "";
	public string File; // resolved through the section's file table
	public XEl Element;
	public Dictionary<string, string> Attr = new( StringComparer.OrdinalIgnoreCase );
	public Dictionary<string, string> Vars = new( StringComparer.OrdinalIgnoreCase );

	public string Text( string name, string fallback = "" ) => Attr.TryGetValue( name, out var v ) ? v : fallback;
	public float Float( string name, float fallback = 0f ) => SomaMap.ParseFloat( Text( name, null ), fallback );
	public bool Bool( string name, bool fallback = false ) => bool.TryParse( Text( name, null ), out var v ) ? v : fallback;
	public float[] Floats( string name ) => SomaMap.ParseFloats( Text( name ) );

	public NVec3 Vec3( string name, NVec3 fallback = default )
	{
		var f = Floats( name );
		return f.Length >= 3 ? new NVec3( f[0], f[1], f[2] ) : fallback;
	}

	public NVec3 Position => Vec3( "WorldPos" );
	public NVec3 Rotation => Vec3( "Rotation" );
	public NVec3 Scale => Vec3( "Scale", NVec3.One );

	public static SomaMapObject From( XEl e, IReadOnlyDictionary<string, string> files )
	{
		var o = new SomaMapObject { Kind = e.Name, Element = e };
		foreach ( var a in e.Attributes() ) o.Attr[a.Name] = a.Value;
		o.Name = o.Text( "Name" );

		if ( files != null && files.TryGetValue( o.Text( e.Name == "Decal" ? "MaterialIndex" : "FileIndex" ), out var file ) )
			o.File = file;

		foreach ( var v in e.Descendants() )
			if ( v.Name == "Var" && v.Attribute( "Name" )?.Value is { } key )
				o.Vars[key] = v.Attribute( "Value" )?.Value ?? "";

		return o;
	}
}

/// <summary>HPL3 is Y up in metres, s&amp;box is Z up in inches. Matches SomaModelConverter's Y_UP basis.</summary>
static class SomaSpace
{
	public const float Inch = 39.3701f;

	public static NVec3 Direction( NVec3 v ) => new( v.Z, v.X, v.Y );
	public static NVec3 Position( NVec3 v ) => Direction( v ) * Inch;
	public static NVec3 Scale( NVec3 v ) => new( v.Z, v.X, v.Y );

	/// <summary>Euler radians in HPL space, applied X then Y then Z.</summary>
	public static NQuat HplRotation( NVec3 euler ) =>
		NQuat.CreateFromAxisAngle( NVec3.UnitZ, euler.Z ) *
		NQuat.CreateFromAxisAngle( NVec3.UnitY, euler.Y ) *
		NQuat.CreateFromAxisAngle( NVec3.UnitX, euler.X );

	/// <summary>The axis swap is a proper rotation, so a quaternion's vector part is just swapped the same way.</summary>
	public static NQuat Convert( NQuat q ) => new( q.Z, q.X, q.Y, q.W );

	public static NQuat Rotation( NVec3 euler ) => Convert( HplRotation( euler ) );
}

sealed class SomaMap
{
	/// <summary>The track files this reads. Terrain is read separately (see Terrain), particles aren't handled yet.</summary>
	public static readonly string[] Tracks =
	[
		"Area", "Billboard", "Decal", "DetailMeshes", "Entity", "Light", "Primitive", "Sound", "StaticObject",
	];

	public List<SomaMapObject> Objects { get; } = [];
	public XEl Settings { get; private set; }
	/// <summary>The .hpm_Terrain document, if the map has a terrain.</summary>
	public XEl Terrain { get; private set; }
	/// <summary>Name patterns the map script switches off as soon as the map starts.</summary>
	public List<string> HiddenAtStart { get; } = [];
	/// <summary>Ambient sounds the map script starts (spots and timer chains).</summary>
	public SomaMapAmbience Ambience { get; private set; } = new();

	public IEnumerable<SomaMapObject> Of( string kind ) => Objects.Where( o => o.Kind == kind );

	/// <param name="hpm">Path of the .hpm file.</param>
	/// <param name="read">Returns a file's text, or null if there's no such file.</param>
	public static SomaMap Load( string hpm, Func<string, string> read, Action<string> warn = null )
	{
		var map = new SomaMap();
		var main = read( hpm ) ?? throw new InvalidDataException( $"Map not found: {hpm}" );
		map.Settings = XEl.Parse( main ).Descendants().FirstOrDefault( e => e.Name == "GlobalSettings" );

		foreach ( var track in Tracks )
		{
			var path = $"{hpm}_{track}";
			try
			{
				if ( read( path ) is { } text ) map.ReadTrack( XEl.Parse( text ) );
			}
			catch ( Exception e )
			{
				warn?.Invoke( $"{path}: {e.Message}" );
			}
		}

		try { if ( read( $"{hpm}_Terrain" ) is { } terrain ) map.Terrain = XEl.Parse( terrain ); }
		catch ( Exception e ) { warn?.Invoke( $"{hpm}_Terrain: {e.Message}" ); }

		var script = read( hpm[..hpm.LastIndexOf( '.' )] + ".hps" );
		if ( script != null )
		{
			map.HiddenAtStart.AddRange( ReadHiddenAtStart( script ) );
			try { map.Ambience = SomaMapAmbience.Read( script ); }
			catch ( Exception e ) { warn?.Invoke( $"{hpm}.hps ambience: {e.Message}" ); }
		}
		return map;
	}

	void ReadTrack( XEl doc )
	{
		foreach ( var section in doc.Descendants().Where( e => e.Name == "Section" ) )
		{
			var files = new Dictionary<string, string>();
			foreach ( var table in section.Elements().Where( e => e.Name.StartsWith( "FileIndex_", StringComparison.Ordinal ) ) )
				foreach ( var f in table.Elements() )
					if ( f.Attribute( "Id" )?.Value is { } id && f.Attribute( "Path" )?.Value is { } path )
						files[id] = path;

			foreach ( var objects in section.Elements().Where( e => e.Name == "Objects" ) )
				foreach ( var e in objects.Elements() )
					Objects.Add( SomaMapObject.From( e, files ) );

			// Detail meshes (grass, flowers) are one element per model with packed instance arrays.
			foreach ( var e in section.Elements().Where( e => e.Name == "DetailMesh" ) )
			{
				var o = SomaMapObject.From( e, null );
				o.File = o.Text( "File" );
				Objects.Add( o );
			}
		}
	}

	public bool IsHiddenAtStart( string name ) => HiddenAtStart.Any( p => Matches( p, name ) );

	/// <summary>
	/// Literal Entity_SetActive( "x", false ) calls that OnStart always runs. Anything inside an if or loop is left alone.
	/// </summary>
	public static List<string> ReadHiddenAtStart( string script )
	{
		var result = new List<string>();
		var start = script.IndexOf( "void OnStart(", StringComparison.Ordinal );
		if ( start < 0 ) return result;

		var depth = 0;
		for ( var i = script.IndexOf( '{', start ); i >= 0 && i < script.Length; i++ )
		{
			var c = script[i];
			if ( c == '/' && i + 1 < script.Length && script[i + 1] == '/' )
			{
				i = script.IndexOf( '\n', i );
				if ( i < 0 ) break;
			}
			else if ( c == '/' && i + 1 < script.Length && script[i + 1] == '*' )
			{
				i = script.IndexOf( "*/", i + 2, StringComparison.Ordinal );
				if ( i < 0 ) break;
				i++;
			}
			else if ( c == '"' )
			{
				i = script.IndexOf( '"', i + 1 );
				if ( i < 0 ) break;
			}
			else if ( c == '{' ) depth++;
			else if ( c == '}' ) { if ( --depth == 0 ) break; }
			else if ( depth == 1 && string.CompareOrdinal( script, i, "Entity_SetActive", 0, 16 ) == 0 )
			{
				var end = script.IndexOf( ';', i );
				if ( end < 0 ) break;
				var call = script[i..end];
				var first = call.IndexOf( '"' );
				var last = call.LastIndexOf( '"' );
				if ( first >= 0 && last > first && call[last..].Contains( "false" ) )
					result.Add( call[(first + 1)..last] );
				i = end;
			}
		}
		return result;
	}

	/// <summary>HPL name wildcards: * is any run of characters.</summary>
	static bool Matches( string pattern, string name )
	{
		var parts = pattern.Split( '*' );
		if ( parts.Length == 1 ) return string.Equals( pattern, name, StringComparison.OrdinalIgnoreCase );
		if ( !name.StartsWith( parts[0], StringComparison.OrdinalIgnoreCase ) ) return false;

		var at = parts[0].Length;
		for ( var i = 1; i < parts.Length - 1; i++ )
		{
			var hit = name.IndexOf( parts[i], at, StringComparison.OrdinalIgnoreCase );
			if ( hit < 0 ) return false;
			at = hit + parts[i].Length;
		}
		return name.Length - at >= parts[^1].Length && name.EndsWith( parts[^1], StringComparison.OrdinalIgnoreCase );
	}

	public static float ParseFloat( string s, float fallback ) =>
		float.TryParse( s, NumberStyles.Float, CultureInfo.InvariantCulture, out var v ) ? v : fallback;

	public static float[] ParseFloats( string s ) =>
		(s ?? "").Split( (char[])null, StringSplitOptions.RemoveEmptyEntries ).Select( x => ParseFloat( x, 0f ) ).ToArray();
}
