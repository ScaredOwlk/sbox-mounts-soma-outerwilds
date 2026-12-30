using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace OverlordMount.Formats;

/// <summary>Everything a creature can be seen doing.</summary>
public enum Move
{
	Idle, IdleCombat, IdleHurt, Fidget, Cheer, Panic, Walk, WalkHurt, Run, RunHurt, RunPanic, Charge,
	StrafeLeft, StrafeRight, StrafeBack, TurnLeft, TurnRight, Swim, SwimIdle,
	Attack, AttackHurt, RunAttack, Ranged, Reload, Block, BlockIdle, Cast, CastStart, Heal,
	CommandSend, CommandRecall, CommandCharge, Hit, Stumble, Knockback, GetUp, Fall, Death, Drown,
	Spawn, Jump, Land, Leap, Latch, ResurrectStart, ResurrectEnd, Revived
}

/// <summary>
/// Sorts the clips of one model into what each is for, by name. The names are those the probe report
/// lists for Overlord II; the first game's follow the same habits.
/// </summary>
public static class Moves
{
	/// <summary>Patterns in order of preference. With All, every match of every pattern is a variation.</summary>
	record Rule( Move Move, bool All, params string[] Patterns );

	static readonly Rule[] Rules =
	[
		new( Move.Idle, false, "^idle_basic_(bl|br|gr|re)$", "^idle_firebasic_re$", "^idle_basic_all$", "^idle_agss", "^guard_idle$", "^imperial_idle$",
			"^idle_basic$", "^idle$", "^idle_main$", "idle_main_regular$", "female_(thin_)?idle_main$", "_idle_01$", "^idle_standing$", "^idle_normal$",
			"_idle_generic$", "^idle_graze$", "^idle_gorilla$", "^warrior_idle$", "^form_idle_moral$", "^idle_stand$", "idle_friendly_look_forward$", "idle" ),
		new( Move.IdleCombat, false, "^idle_guard_(bl|br|gr|re)$", "^idle_guard_all$", "^idle_combat", "^combat_idle$", "combat_weapon_idle", "combat_unarmed_idle",
			"^fencing_idle$", "^idle_hostile$", "^idle_watchful$", "^idle_mad$", "^free_idle_combat$", "harpoon_idle_agrassive" ),
		new( Move.IdleHurt, false, "idle_low_moral$", "^idle_low$", "idle_main_supressed$" ),
		new( Move.Fidget, true, "^idle_fun_(?!waitatbomb|wheel|callback)", "^idle_relax", "^idle_panting", "^idle_taunt", "idle_talk", "talk_gesture", "arrogant",
			"idle_scratch", "idle_look", "special_idle", "idle_special", "kneel_pray", "kneel_idle", "dance_idle", "drunk_(laugh|talk|drink)", "clap",
			"idle_form_moral_(look|scratch)", "^form_idle_moral_(look|scratch)$", "idle_smellhand", "idle_scratch", "^idle_stretch$", "bleeting",
			"_idle_special$", "idle_main_variant", "^idle2$", "frolicking", "^taunt" ),
		new( Move.Cheer, true, "^idle_cheer", "^idle_salute", "^idle_praising" ),
		new( Move.Panic, true, "idle_panic", "panic_idle", "idlepanic", "idle_main_afraid$" ),
		new( Move.Walk, false, "^move_walk_all$", "^walk_agss$", "^guard_walk$", "^imperial_walk$", "^form_walk_moral$", "^walk_march$", "move_walk$",
			"_walk_01$", "^walk$", "^walk_motionbone$", "^walk_relaxed$", "^walk_stand$", "^walk_gorilla", "_walk$", "^walk" ),
		new( Move.WalkHurt, false, "walk_march_low_moral", "walk_low_moral", "move_walk_supressed" ),
		new( Move.Run, false, "^move_run_smallstep_bl$", "^move_run_largestep_(re|br|gr)$", "^move_run_largestep_all$", "^move_run_smallstep$", "^run_agss$",
			"^combat_run$", "^form_run_moral$", "^run_moral$", "move_run$", "_run$", "^run$", "^run_gorilla", "^run_stand$", "^runforw3$", "^running$", "^run" ),
		new( Move.RunHurt, false, "run_low_moral" ),
		new( Move.RunPanic, false, "panic_run", "run_panic", "run_flee", "run_escape" ),
		new( Move.Charge, false, "^move_sprint_all$", "^form_charge$", "^charge$", "^spell_minion_charge_run", "charge_run", "move_charge" ),
		new( Move.StrafeLeft, false, "^strave_left", "^move_leapleft" ),
		new( Move.StrafeRight, false, "^strave_right", "^move_leapright" ),
		new( Move.StrafeBack, false, "^strave_back" ),
		new( Move.TurnLeft, false, "^move_turn_left_all$", "^turn90_left$", "turn_?left_?90", "turnstand_left_45", "turnleft45", "turn_?left_?45", "turn_?left", "^90_?left$" ),
		new( Move.TurnRight, false, "^move_turn_right_all$", "^turn90_right$", "turn_?right_?90", "turnstand_right_45", "turnright45", "turn_?right_?45", "turn_?right", "^90_?right$" ),
		new( Move.Swim, false, "^skill_swimming$", "swim_run", "swim_move", "swim_walk", "^swim$" ),
		new( Move.SwimIdle, false, "treading_water$", "swim_idle" ),
		new( Move.Attack, true, "^strike_(low|medium|high)_claw", "^strike_bl$", "^strike_fence", "^strike_kick", "^strike_spitfire",
			"^st[12]_strike", "^360_strike$", "^final_strike$", "^kick$", "^form_strike_moral", "^free_strike", "^attack_short", "^strike$", "^strike[12]$", "^strike_[12]$",
			"^strike_serie_[0-9]", "^strike_360$", "^strike_(low|mid|high)(?!.*(club|sword))", "^strike_(sweep|knock)", "^strike_punch$", "^strike_standing$", "^strike_gorilla$",
			"combat_weapon_strike", "combat_unarmed_(punch|kick)", "^attack_(low|high|charge)$", "^bite", "^snap$", "^warrior_lunge", "^harpoon_strike_(low|mid|high)",
			"^forward_strike$", "^strike(90|180)", "^strikepower$", "^strike_attack", "^combat_punch", "^strike_forward", "^strike_single" ),
		new( Move.AttackHurt, true, "strike_low_moral", "charge_low_moral" ),
		new( Move.RunAttack, true, "^attack_running$", "^strike_charge_attack", "^new_strike_charge_attack", "^run_target$" ),
		new( Move.Ranged, true, "^strike_throw_fireball", "^archer_shoot$", "^shoot$", "^red_trow$", "^throw$", "^throw_object", "^snowball_throw$",
			"harpoon_strike_throw", "^thrower", "^shootfire", "^flame_attack", "^spit" ),
		new( Move.Reload, false, "^reload$" ),
		new( Move.Block, true, "^blocking_[0-9]", "^form_shield_push$" ),
		new( Move.BlockIdle, false, "^blocking_idle$", "shieldup" ),
		new( Move.Cast, true, "^spell_whip", "^spell_target_chaos", "^spell_halo_chaos", "^spell_minion_missile", "^spell_minion_sacrefice", "^halo_stage",
			"^spell_target_charge2$", "^call_creatures_short$", "^skill_shockwave$", "^shockwave" ),
		new( Move.CastStart, false, "^spell_start$", "^call_creatures_init$" ),
		new( Move.Heal, false, "^spell_halo_enchant", "^heal$" ),
		new( Move.CommandSend, false, "^send_hand", "^point$" ),
		new( Move.CommandRecall, false, "^callback" ),
		new( Move.CommandCharge, false, "^sweeping" ),
		new( Move.Hit, true, "^hit_(backward|forward)", "^hit$", "^hitpose", "_hit$", "^hit_stand$", "^hit_pose", "^deer_hit$" ),
		new( Move.Stumble, true, "stumble_?(front|back|left|right|forward|fordward)" ),
		new( Move.Knockback, true, "knockback" ),
		new( Move.GetUp, true, "getup", "get_up$", "^standup", "_standup", "^stand_up$" ),
		new( Move.Fall, true, "^falldown(?!_standup)", "^fall_forwards$", "^fallbackwards$", "^fall_backwards$", "_(backward|forward)s?_fall$", "fallbackwards$", "^plummet_fall$" ),
		new( Move.Death, true, "^death_(backward|forward|left|right|instant|fallforward|backforward)_all$", "^new_death_fallbackward", "death(?!.*(pose|being|drown|getup|water))",
			"^die", "_die[0-9]?$", "^dead$", "^dying" ),
		new( Move.Drown, false, "^death_drowning", "^skill_die_in_water$", "drown" ),
		new( Move.Spawn, false, "^jump_out_basic", "^dig_?out$", "^spawn$", "^appear$" ),
		new( Move.Jump, false, "^jump_into_basic", "^jump_takeoff", "^jump_anticipation$", "^jump_into$", "^jump_start$", "^jump" ),
		new( Move.Land, false, "^jump_landing", "^jump_land", "^fall_hitground$", "^plummet_land$" ),
		new( Move.Leap, false, "^strike_leapattack$", "^move_dash_leapto", "^jump_air$", "^fall_fly$" ),
		new( Move.Latch, true, "^new_strike_charge_attack", "^strike_charge_attack", "^attach$" ),
		new( Move.ResurrectStart, false, "^skill_resurrect_start_1bl$", "^resurr?ect" ),
		new( Move.ResurrectEnd, false, "^skill_resurrect_end_1bl$" ),
		new( Move.Revived, false, "^death_beingresurrect", "^death_getup_backward", "^skill_tempresurrect" ),
	];

	static readonly string[] CommonFidgets = ["Idle_Relax_All", "Idle_Fun_Burp_All", "Idle_Fun_Dance_All", "Idle_Fun_SuckUp_All",
		"Idle_Fun_OuchMyToe_All", "Idle_Confused_All"];

	/// <summary>
	/// Minion clips picked by hand from Overlord II's [MINION]ANIM. Left out on purpose: upper or lower body
	/// halves ("TO_", "_UpperbodyOnly"), and clips that need a bomb, mug, lever, fence or carried item.
	/// </summary>
	static Dictionary<Move, string[]> Minion( string colour )
	{
		var table = new Dictionary<Move, string[]>
		{
			[Move.Idle] = ["Idle_Basic_All"],
			[Move.IdleCombat] = ["Idle_Guard_All"],
			[Move.Fidget] = [.. CommonFidgets, "Idle_Fun_Bully_All", "Idle_Fun_Pee_All"],
			[Move.Cheer] = ["Idle_Cheer_All", "Idle_Cheer_Jump_All"],
			[Move.Panic] = ["Idle_Panic_All"],
			[Move.Walk] = ["Move_Walk_ALL"],
			[Move.Run] = ["Move_Run_LargeStep_All"],
			[Move.RunPanic] = ["Move_Run_FromBombPanic_All"],
			[Move.Charge] = ["Move_Sprint_All"],
			[Move.Swim] = ["Skill_Swimming"],
			[Move.SwimIdle] = ["Skill_Idle_treading_Water"],
			[Move.Attack] = ["Strike_Low_Claw_All", "Strike_Medium_Claw_All", "Strike_High_Claw_All"],
			[Move.Hit] = ["Hit_Forward_All", "Hit_Backward_All"],
			[Move.Stumble] = ["Stumble_Front", "Stumble_Back", "Stumble_Left", "Stumble_Right"],
			[Move.GetUp] = ["Death_Getup_Forward_All", "Death_Getup_Backward_All"],
			[Move.Death] = ["Death_Forward_All", "Death_Backward_All", "Death_Left_All", "Death_Right_All", "Death_Instant_All",
				"Death_FallForward_All", "NEW_Death_FallBackward_All", "Death_BackForward_All"],
			[Move.Drown] = ["Death_Drowning_All"],
			[Move.Spawn] = ["Jump_Out_Basic_All"],
			[Move.Jump] = ["Jump_Into_Basic_All"],
			[Move.Land] = ["Jump_Landing_All"],
			[Move.Revived] = ["Death_BeingResurrect_All"],
		};

		switch ( colour )
		{
			case "br":
				table[Move.Attack] = ["Strike_Low_Claw_All", "Strike_Medium_Claw_All", "Strike_High_Claw_All", "Strike_Kick_BR"];
				table[Move.RunAttack] = ["NEW_Strike_Charge_Attack_Seq_All"];
				break;
			case "re":
				// Reds carry their fire.
				table[Move.Idle] = ["Idle_FireBasic_RE"];
				table[Move.IdleCombat] = ["Idle_FireBasic_Fireball_RE"];
				table[Move.Fidget] = [.. CommonFidgets, "Idle_FireBasic_Relax_RE", "Idle_FirePlayingBall_RE", "Idle_Soccer_RE"];
				table[Move.Run] = ["Move_Run_LargeStep_RE"];
				table[Move.Ranged] = ["Strike_Throw_FireBall_RE"];
				break;
			case "gr":
				table[Move.Idle] = ["Idle_Basic_GR"];
				table[Move.IdleCombat] = ["Idle_Guard_GR"];
				table[Move.Fidget] = [.. CommonFidgets, "Idle_Panting_GR"];
				table[Move.Run] = ["Move_Run_SmallStep"];
				table[Move.Charge] = ["Move_Run_DashStep_GR"];
				table[Move.Leap] = ["Strike_Charge_Into_GR"];
				table[Move.Latch] = ["Strike_Charge_Attack_GR"];
				break;
			case "bl":
				table[Move.Idle] = ["Idle_Basic_BL"];
				table[Move.Fidget] = [.. CommonFidgets, "Idle_Relax_BL"];
				table[Move.Run] = ["Move_Run_SmallStep_BL"];
				table[Move.Attack] = ["Strike_BL", "Strike_Low_Claw_All", "Strike_Medium_Claw_All"];
				table[Move.ResurrectStart] = ["Skill_Resurrect_Start_1BL"];
				table[Move.ResurrectEnd] = ["Skill_Resurrect_End_1BL"];
				break;
		}
		return table;
	}

	static readonly HashSet<Move> Looping = [Move.Idle, Move.IdleCombat, Move.IdleHurt, Move.Panic, Move.Walk, Move.WalkHurt,
		Move.Run, Move.RunHurt, Move.RunPanic, Move.Charge, Move.StrafeLeft, Move.StrafeRight, Move.StrafeBack, Move.Swim,
		Move.SwimIdle, Move.BlockIdle];

	static readonly HashSet<string> MinionLoops = new( new[] { "br", "re", "gr", "bl" }
		.SelectMany( c => Minion( c ).Where( e => Looping.Contains( e.Key ) ).SelectMany( e => e.Value ) ), StringComparer.OrdinalIgnoreCase );

	static readonly Regex Suffix = new( "_1?(br|bl|re|gr|je|co|ex|sm|fl|tut)(?=$|_)", RegexOptions.Compiled );

	/// <summary>Cutscene takes and poses are not moves.</summary>
	public static bool Skip( string clip ) => clip.StartsWith( "CS", StringComparison.OrdinalIgnoreCase )
		|| clip.Contains( "camera", StringComparison.OrdinalIgnoreCase ) || clip.Contains( "tmp", StringComparison.OrdinalIgnoreCase );

	/// <param name="colour">"br", "re", "gr" or "bl" for a minion, so it only takes its own colour's clips; otherwise null.</param>
	public static Dictionary<Move, string[]> Sort( IEnumerable<string> clips, string colour = null )
	{
		var names = clips.Where( c => !Skip( c ) ).Where( c => colour is null || Own( c, colour ) )
			.OrderBy( c => c.Length ).ThenBy( c => c, StringComparer.OrdinalIgnoreCase ).ToList();
		var result = new Dictionary<Move, string[]>();
		if ( colour is not null )
		{
			var have = names.ToDictionary( n => n, n => n, StringComparer.OrdinalIgnoreCase );
			foreach ( var (move, wanted) in Minion( colour ) )
			{
				var found = wanted.Where( have.ContainsKey ).Select( w => have[w] ).ToArray();
				if ( found.Length > 0 ) result[move] = found;
			}
			// The first game names its clips differently: fall back to the patterns there.
			if ( result.ContainsKey( Move.Idle ) && result.ContainsKey( Move.Run ) ) return result;
			result.Clear();
		}
		foreach ( var rule in Rules )
		{
			var found = new List<string>();
			foreach ( var pattern in rule.Patterns )
			{
				var matches = names.Where( n => !found.Contains( n ) && !(OnLand( rule.Move ) && n.Contains( "swim", StringComparison.OrdinalIgnoreCase )) && Regex.IsMatch( n, pattern, RegexOptions.IgnoreCase ) ).ToList();
				if ( matches.Count == 0 ) continue;
				if ( !rule.All )
				{
					found.Add( matches[0] );
					break;
				}
				found.AddRange( matches );
			}
			if ( found.Count > 0 ) result[rule.Move] = found.ToArray();
		}
		return result;
	}

	static bool OnLand( Move move ) => move is Move.Idle or Move.Walk or Move.Run;

	static bool Own( string clip, string colour )
	{
		var suffix = Suffix.Match( clip.ToLowerInvariant() );
		return !suffix.Success || suffix.Groups[1].Value == colour;
	}

	/// <summary>Moves that carry the creature over the ground, so travel stored in the clip is taken out and given to the body.</summary>
	public static bool Travels( string clip ) => Sort( [clip] ).Keys.Any( m => m is Move.Walk or Move.WalkHurt or Move.Run or Move.RunHurt
		or Move.RunPanic or Move.Charge or Move.StrafeLeft or Move.StrafeRight or Move.StrafeBack or Move.Swim or Move.Attack
		or Move.AttackHurt or Move.RunAttack or Move.Stumble or Move.Knockback or Move.Latch or Move.Leap or Move.TurnLeft or Move.TurnRight )
		|| clip.Contains( "motion", StringComparison.OrdinalIgnoreCase ) || clip.StartsWith( "Move_", StringComparison.OrdinalIgnoreCase );

	public static bool Loops( string clip ) => MinionLoops.Contains( clip ) || Sort( [clip] ).Keys.Any( Looping.Contains );

	/// <summary>Namespaces other than the model's own whose clips are made for its skeleton.</summary>
	public static IEnumerable<string> Namespaces( string modelNamespace, string modelName )
	{
		var space = modelNamespace.Trim( '[', ']' ).ToUpperInvariant();
		yield return space;
		if ( space.StartsWith( "MINION_" ) || space.EndsWith( "_MINION" ) ) yield return "MINION";
		bool soldier = space.StartsWith( "LEGIONAIR" ) || space.StartsWith( "CENTURION" );
		if ( soldier && space != "LEGIONAIR_GUARD" && space != "CENTURIONS" ) yield return "LEGIONAIR";
		bool citizen = new[] { "EMPIRE_", "SLUM_", "TOWNSFOLK" }.Any( space.StartsWith );
		if ( !soldier && !citizen ) yield break;
		var text = (space + " " + modelName).ToUpperInvariant();
		yield return text.Contains( "FAT" ) ? "HUMAN_SHARED_FAT"
			: text.Contains( "SKINNY" ) || text.Contains( "FEMALE" ) ? "HUMAN_SHARED_SKINNY" : "HUMAN_SHARED_NORMAL";
	}
}
