using System;
using System.Collections.Generic;
using System.Linq;

namespace OverlordMount.Formats;

public enum Role { Unknown, MinionBrown, MinionRed, MinionGreen, MinionBlue, Overlord, Enemy, Friendly }

public enum Motion { Idle, Walk, Run, Melee, Ranged, Cast, Death, Jump, Swim, Drown, Latch, Heal }

/// <summary>
/// Guesses which creature a model is and which clip is which motion, by name.
/// These two tables are the things to tune from the probe report.
/// </summary>
public static class Catalog
{
	static readonly string[] NotCreatures = ["weapon", "armour", "armor", "helmet", "statue", "corpse", "prop"];
	static readonly string[] Friendlies = ["peasant", "villager", "maiden", "mistress", "gnarl", "jester", "smith", "civilian", "slave", "citizen", "townsfolk"];
	static readonly string[] Enemies = ["halfling", "hobbit", "elf", "elves", "dwarf", "soldier", "knight", "guard", "bandit", "rogue", "zombie", "skeleton", "troll",
		"beetle", "sheep", "spider", "wolf", "legion", "empire", "centurion", "yeti", "seal", "gnome", "fairy", "succubus", "ghost", "wizard", "warrior", "hero", "ent", "unicorn"];

	public static Role RoleOf( string name, string chunk )
	{
		var text = (name + " " + chunk).ToLowerInvariant();
		var words = text.Split( [' ', '_', '[', ']', '\\', '-', '.', '(', ')'], StringSplitOptions.RemoveEmptyEntries )
			.Select( w => w.TrimEnd( "0123456789".ToCharArray() ) ).ToHashSet();
		if ( NotCreatures.Any( words.Contains ) ) return Role.Unknown;
		if ( text.Contains( "minion" ) )
			return words.Contains( "red" ) ? Role.MinionRed : words.Contains( "green" ) ? Role.MinionGreen
				: words.Contains( "blue" ) ? Role.MinionBlue : words.Contains( "brown" ) ? Role.MinionBrown : Role.Friendly;
		if ( words.Contains( "overlord" ) && !words.Contains( "tower" ) && !words.Contains( "overlordtower" ) ) return Role.Overlord;
		if ( Friendlies.Any( words.Contains ) ) return Role.Friendly;
		return Enemies.Any( words.Contains ) ? Role.Enemy : Role.Unknown;
	}

	/// <summary>Cutscene, face rig and retired templates, not worth a menu entry.</summary>
	public static bool Hidden( string name ) => name.StartsWith( "CS", StringComparison.Ordinal )
		|| new[] { "obsolete", "facefx", "noname", "old" }.Any( w => name.Contains( w, StringComparison.OrdinalIgnoreCase ) );

	/// <summary>Lower is a better stand-in for a plain minion: level 0 before temporary, distant or costume models.</summary>
	public static int Rank( string name )
	{
		var text = name.ToLowerInvariant();
		int rank = text.Contains( "l0" ) ? 0 : 1;
		foreach ( var bad in new[] { "temp", "lod", "black", "colorless", "legion", "drummer", "cs_", "facefx" } )
			if ( text.Contains( bad ) ) rank += 2;
		return rank;
	}

	static readonly Dictionary<Motion, string[]> Keys = new()
	{
		[Motion.Idle] = ["idle", "stand", "breath", "wait"],
		[Motion.Walk] = ["walk"],
		[Motion.Run] = ["run", "charge", "sprint"],
		[Motion.Melee] = ["attack", "slash", "stab", "hit_", "swing", "bite", "melee", "chop"],
		[Motion.Ranged] = ["throw", "fireball", "shoot", "ranged", "fire_attack"],
		[Motion.Cast] = ["cast", "spell", "magic"],
		[Motion.Death] = ["death", "die", "dying"],
		[Motion.Jump] = ["jump", "leap", "pounce"],
		[Motion.Swim] = ["swim"],
		[Motion.Drown] = ["drown"],
		[Motion.Latch] = ["backstab", "latch", "climb", "onback", "stab"],
		[Motion.Heal] = ["heal", "revive", "resurrect"],
	};

	/// <summary>The best clip for a motion, or null. Shorter names win: "Run" before "Run_Carry_Barrel".</summary>
	public static string Pick( IEnumerable<string> clips, Motion motion )
	{
		foreach ( var key in Keys[motion] )
			if ( clips.Where( c => c.Contains( key, StringComparison.OrdinalIgnoreCase ) ).OrderBy( c => c.Length ).FirstOrDefault() is { } clip )
				return clip;
		return null;
	}

	/// <summary>A clip fits a skeleton when at least 70 % of its tracks, and at least 3, name one of its bones.</summary>
	public static bool Fits( ClipData clip, HashSet<string> bones )
	{
		int hit = clip.Tracks.Count( t => bones.Contains( t.Bone ) );
		return hit >= 3 && hit * 10 >= clip.Tracks.Count * 7;
	}
}
