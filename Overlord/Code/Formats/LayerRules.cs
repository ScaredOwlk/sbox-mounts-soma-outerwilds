// Which layers of a map to show. The game's scripts switch them as the story goes; these are the choices for a sandbox.
using System;
using System.Collections.Generic;
using System.Linq;

namespace OverlordMount.Formats;

public static class LayerRules
{
	const string Base = "BASE";
	/// <summary>A state names a group, "TO_CRANE"; the layers may add to it, "TO_CRANE_PRESENT" and "TO_CRANE_EMPTY".</summary>
	static readonly string[] Present = { "_ON", "_PRESENT", "_TRUE", "_THERE" };
	static readonly string[] Characters = { "KELDA", "FAY", "GHOSTFAY", "JUNO" };

	/// <summary>Cut scene actors, things not yet bought or built and characters who have not arrived start hidden.</summary>
	public static bool ShownAtFirst( string layer, IReadOnlyCollection<string> all )
	{
		var name = layer.ToUpperInvariant();
		if ( name == Base ) return true;
		if ( name.StartsWith( "CS_" ) || name.StartsWith( "CW_" ) ) return false;
		if ( Present.Any( name.EndsWith ) || Characters.Contains( name ) ) return false;
		// Stages of one place: only the last one.
		if ( name is "CAVERN" or "SCAFFOLDING" && all.Any( l => l.Equals( "FINISHED", StringComparison.OrdinalIgnoreCase ) ) ) return false;
		return true;
	}

	/// <summary>Applies one row of a map state. The base layer is never switched: without it there is no map.</summary>
	public static void Switch( Dictionary<string, bool> on, string group, bool show )
	{
		foreach ( var layer in on.Keys.ToList() )
		{
			if ( layer.Equals( Base, StringComparison.OrdinalIgnoreCase ) ) continue;
			if ( layer.Equals( group, StringComparison.OrdinalIgnoreCase ) || Present.Any( p => layer.Equals( group + p, StringComparison.OrdinalIgnoreCase ) ) ) on[layer] = show;
			else if ( layer.Equals( group + "_EMPTY", StringComparison.OrdinalIgnoreCase ) ) on[layer] = !show;
		}
	}
}
