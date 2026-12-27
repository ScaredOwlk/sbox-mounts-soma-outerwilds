using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;

namespace Soma;

public sealed record SomaAnimEvent( string Name, float Time, string Type, string Value );

/// <summary>One animation registered on an HPL3 entity. Speed may be negative (play backwards).</summary>
/// <summary>A collision shape from an .ent: Box, Cylinder, Capsule or Sphere, in entity space (HPL metres, Y up).</summary>
public sealed record SomaShape( string Type, float[] Pos, float[] Euler, float[] Scale );

/// <summary>A PointLight or SpotLight from an .ent, with the bone it is attached to (HPL metres, Y up).</summary>
public sealed record SomaEntLight( string Kind, string Name, string Bone, float[] Color, float Brightness, float Radius, float Fov, bool Shadows, float[] Rotation );

public sealed record SomaAnimationRef( string Name, string File, float Speed, List<SomaAnimEvent> Events = null );

/// <summary>
/// The parts of an HPL3 .ent file the mount needs: mesh, animations, physics mass, entity type.
/// Parsing is deliberately lenient: element names are matched anywhere in the document.
/// </summary>
public sealed class SomaEntity
{
	public string Path { get; init; }
	public string MeshFile { get; set; }
	public string ResolvedMesh { get; set; }
	public string EntityType { get; set; } = "";
	public List<SomaAnimationRef> Animations { get; } = new();
	public float Mass { get; set; }
	public bool HasBodies { get; set; }
	/// <summary>Bodies with mass, which gravity moves. A mass of 0 means the body is fixed in place.</summary>
	public int MovingBodies { get; set; }
	/// <summary>Hinges, sliders and so on. Doors and drawers have them; free-standing props don't.</summary>
	public int JointCount { get; set; }
	/// <summary>The shapes bodies are built from. HPL collides with these, not with the render mesh.</summary>
	public List<SomaShape> Shapes { get; } = new();
	public float LinearDamping { get; set; }
	public float AngularDamping { get; set; }
	public bool IsStaticObject { get; init; }

	/// <summary>All UserDefinedVariables (Health, CharBodySize, CharMover_WalkAnim, HeadTracker_Bones ...).</summary>
	public Dictionary<string, string> Vars { get; } = new( StringComparer.OrdinalIgnoreCase );

	/// <summary>Lights the entity carries (eyes, head lamps), each with the bone it follows.</summary>
	public List<SomaEntLight> Lights { get; } = new();

	/// <summary>Bone names from the entity's Bones block, in file order.</summary>
	public List<string> Bones { get; } = new();

	/// <summary>HPL3 units are metres; s&box units are inches.</summary>
	public const float Metre = 39.37f;

	public bool IsSwimBot => EntityType.Contains( "swimbot", StringComparison.OrdinalIgnoreCase );

	/// <summary>Any model with "kate" at the start of a word in its file name (agent_swimbot_kate, katebot_02 ...) gets Kate's AI.</summary>
	public bool IsKate
	{
		get
		{
			var name = System.IO.Path.GetFileNameWithoutExtension( Path );
			for ( var i = name.IndexOf( "kate", StringComparison.OrdinalIgnoreCase ); i >= 0; i = name.IndexOf( "kate", i + 1, StringComparison.OrdinalIgnoreCase ) )
				if ( i == 0 || !char.IsLetter( name[i - 1] ) ) return true;
			return false;
		}
	}

	/// <summary>Agent_Construct_Worker (Worker_Medium_Infected) is a swim bot in everything but its entity type name.</summary>
	public bool IsWorker => EntityType.Replace( "_", "" ).Contains( "constructworker", StringComparison.OrdinalIgnoreCase );

	public bool IsLeviathan => System.IO.Path.GetFileNameWithoutExtension( Path ).Contains( "leviathan", StringComparison.OrdinalIgnoreCase );

	/// <summary>Moves in three dimensions: a swim bot, the construct worker, Kate.</summary>
	public bool IsSwimmer => IsSwimBot || IsWorker || IsKate;

	public string Var( string name, string fallback = "" ) => Vars.TryGetValue( name, out var v ) && !string.IsNullOrWhiteSpace( v ) ? v : fallback;
	public float VarFloat( string name, float fallback ) => Float( Vars.TryGetValue( name, out var v ) ? v : null, fallback );
	public bool VarBool( string name, bool fallback ) => Vars.TryGetValue( name, out var v ) && bool.TryParse( v, out var b ) ? b : fallback;

	public Vector3? VarVec3( string name )
	{
		if ( !Vars.TryGetValue( name, out var v ) ) return null;
		var p = v.Split( ' ', StringSplitOptions.RemoveEmptyEntries );
		if ( p.Length < 3 ) return null;
		return new Vector3( Float( p[0], 0 ), Float( p[1], 0 ), Float( p[2], 0 ) );
	}

	public string[] VarList( string name ) => Var( name ).Split( ' ', StringSplitOptions.RemoveEmptyEntries );

	public string Title => System.IO.Path.GetFileNameWithoutExtension( Path ).Replace( '_', ' ' );

	public static SomaEntity FromMesh( string rel ) => new()
	{
		Path = rel,
		MeshFile = rel,
		ResolvedMesh = null, // resolved lazily by the converter
		HasBodies = true,
		IsStaticObject = true,
	};

	public static SomaEntity Parse( string rel, Stream stream )
	{
		var doc = XEl.Parse( stream );
		var ent = new SomaEntity { Path = rel };
		var shapeDefs = new Dictionary<string, SomaShape>();
		var shapeRefs = new HashSet<string>();
		var lightDefs = new List<(string Id, SomaEntLight Light)>();
		var lightBones = new Dictionary<string, string>();

		foreach ( var el in doc.Descendants() )
		{
			switch ( el.Name )
			{
				case "Shape":
					// Definitions carry a ShapeType; the ones inside a Body only name an ID.
					if ( Attr( el, "ShapeType" ) is { } shapeType && Attr( el, "ID" ) is { } shapeId )
						shapeDefs[shapeId] = new SomaShape( shapeType, Floats( Attr( el, "WorldPos" ) ), Floats( Attr( el, "Rotation" ) ), Floats( Attr( el, "Scale" ) ) );
					break;

				case "Mesh":
					ent.MeshFile ??= Attr( el, "Filename" ) ?? Attr( el, "FileName" ) ?? Attr( el, "File" );
					break;

				case "Animation":
					{
						var name = Attr( el, "Name" );
						var file = Attr( el, "File" );
						if ( name is not null && file is not null )
						{
							var events = new List<SomaAnimEvent>();
							foreach ( var child in el.Elements() )
								if ( child.Name == "Event" )
									events.Add( new SomaAnimEvent( Attr( child, "Name" ), Float( Attr( child, "Time" ), 0f ), Attr( child, "Type" ), Attr( child, "Value" ) ) );
							ent.Animations.Add( new SomaAnimationRef( name, file, Float( Attr( el, "Speed" ), 1f ), events ) );
						}
						break;
					}

				case "Bone":
					if ( Attr( el, "Name" ) is { } boneName )
					{
						ent.Bones.Add( boneName );
						// <Children><Child ID="58"/></Children>: what is attached to this bone.
						foreach ( var child in el.Descendants() )
							if ( child.Name == "Child" && Attr( child, "ID" ) is { } childId ) lightBones[childId] = boneName;
					}
					break;

				case "PointLight":
				case "SpotLight":
					if ( Attr( el, "ID" ) is { } lightId )
						lightDefs.Add( (lightId, new SomaEntLight( el.Name, Attr( el, "Name" ) ?? el.Name, null, Floats( Attr( el, "DiffuseColor" ) ),
							Float( Attr( el, "Brightness" ), 1f ), Float( Attr( el, "Radius" ), 1f ), Float( Attr( el, "FOV" ), 1f ),
							string.Equals( Attr( el, "CastShadows" ), "true", StringComparison.OrdinalIgnoreCase ), Floats( Attr( el, "Rotation" ) ) )) );
					break;

				case "Body":
					ent.HasBodies = true;
					foreach ( var child in el.Elements() )
						if ( child.Name == "Shape" && Attr( child, "ID" ) is { } refId ) shapeRefs.Add( refId );
					{
						var mass = Float( Attr( el, "Mass" ), 0f );
						ent.Mass += mass;
						if ( mass > 0f && !string.Equals( Attr( el, "HasGravity" ), "false", StringComparison.OrdinalIgnoreCase ) )
						{
							// The first moving body sets the damping; props only have one.
							if ( ent.MovingBodies == 0 )
							{
								ent.LinearDamping = Float( Attr( el, "LinearDamping" ), 0.1f );
								ent.AngularDamping = Float( Attr( el, "AngularDamping" ), 0.1f );
							}
							ent.MovingBodies++;
						}
					}
					break;

				case "JointHinge":
				case "JointBall":
				case "JointSlider":
				case "JointScrew":
					ent.JointCount++;
					break;

				case "UserDefinedVariables":
					ent.EntityType = Attr( el, "EntityType" ) ?? Attr( el, "Type" ) ?? ent.EntityType;
					break;

				case "Var":
					{
						var vname = Attr( el, "Name" );
						var value = Attr( el, "Value" );
						if ( vname is null ) break;
						ent.Vars[vname] = value ?? "";
						if ( string.Equals( vname, "EntityType", StringComparison.OrdinalIgnoreCase ) )
							ent.EntityType = value ?? ent.EntityType;
						break;
					}
			}
		}

		foreach ( var (id, light) in lightDefs )
			ent.Lights.Add( light with { Bone = lightBones.TryGetValue( id, out var bone ) ? bone : null } );

		foreach ( var (id, shape) in shapeDefs )
			if ( shapeRefs.Count == 0 || shapeRefs.Contains( id ) ) ent.Shapes.Add( shape );

		return ent;
	}

	static float[] Floats( string s )
	{
		var f = new float[3];
		if ( s is null ) return f;
		var parts = s.Split( ' ', StringSplitOptions.RemoveEmptyEntries );
		for ( int i = 0; i < 3 && i < parts.Length; i++ ) f[i] = Float( parts[i], 0f );
		return f;
	}

	/// <summary>
	/// Heuristic for "this is a character": an agent-like entity type, or a walk/run cycle.
	/// </summary>
	public bool LooksLikeNpc
	{
		get
		{
			var type = EntityType.ToLowerInvariant();
			if ( type.StartsWith( "agent" ) || type.Contains( "npc" ) || type.Contains( "critter" ) || IsKate ) return true;
			if ( type.StartsWith( "prop" ) ) return false; // e.g. Prop_Rigid with a twitching clip is still a prop

			return Animations.Any( a => IsLocomotion( a.Name ) );
		}
	}

	public string FindAnimation( params string[] keywords )
	{
		foreach ( var k in keywords )
		{
			var hit = Animations.FirstOrDefault( a => a.Name.Contains( k, StringComparison.OrdinalIgnoreCase ) );
			if ( hit is not null )
				return hit.Name;
		}
		return null;
	}

	static bool IsLocomotion( string name ) =>
		name.Contains( "walk", StringComparison.OrdinalIgnoreCase ) || name.Contains( "run", StringComparison.OrdinalIgnoreCase );

	static string Attr( XEl el, string name ) =>
		el.Attributes().FirstOrDefault( a => string.Equals( a.Name, name, StringComparison.OrdinalIgnoreCase ) )?.Value;

	static float Float( string s, float fallback ) =>
		float.TryParse( s, NumberStyles.Float, CultureInfo.InvariantCulture, out var v ) ? v : fallback;
}
