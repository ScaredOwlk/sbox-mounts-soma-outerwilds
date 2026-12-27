using System;

namespace Soma;

/// <summary>
/// HPL's "effect base color" for a character: one brightness multiplier over everything that glows on it.
/// Scripts set it (SetEffectBaseColor) or fade it (FadeEffectBaseColor) as the creature changes state. Here it drives the
/// self-illumination of the model's materials. It works on per-character copies, so other users of the same material don't change.
/// </summary>
public sealed class SomaEffects : Component
{
	/// <summary>
	/// SOMA's glow is faint next to s&box's lighting, so everything is boosted by this much on top of the script's level.
	/// </summary>
	public static float EmissionGain = 3f;

	/// <summary>The effects of a character, added if it has none yet.</summary>
	public static SomaEffects For( GameObject go )
	{
		var effects = go.GetComponent<SomaEffects>();
		return effects.IsValid() ? effects : go.AddComponent<SomaEffects>();
	}

	/// <summary>HPL's default before a script sets it.</summary>
	[Property] public float Level { get; set; } = 1f;

	float from, target, duration, elapsed;
	bool fading;

	readonly List<(Material Copy, float Scale)> glowing = [];
	float applied = -1f;

	/// <summary>Jump straight to a level (SetEffectBaseColor).</summary>
	public void Set( float level )
	{
		fading = false;
		Level = level;
	}

	/// <summary>Move to a level over some seconds (FadeEffectBaseColor).</summary>
	public void Fade( float level, float seconds )
	{
		if ( seconds <= 0f ) { Set( level ); return; }
		from = Level;
		target = level;
		duration = seconds;
		elapsed = 0f;
		fading = true;
	}

	protected override void OnStart()
	{
		foreach ( var renderer in GetComponentsInChildren<SkinnedModelRenderer>( true ) )
		{
			var count = renderer.Materials.Count;
			for ( var i = 0; i < count; i++ )
			{
				var original = renderer.Materials.GetOriginal( i );
				if ( original is null || original.GetFeature( "F_SELF_ILLUM" ) != 1 ) continue;

				var copy = original.CreateCopy();
				renderer.Materials.SetOverride( i, copy );
				glowing.Add( (copy, 1f) );
			}
		}

		Apply( true );
	}

	protected override void OnUpdate()
	{
		if ( fading )
		{
			elapsed += Time.Delta;
			var t = Math.Clamp( elapsed / duration, 0f, 1f );
			Level = from + (target - from) * t;
			if ( t >= 1f ) fading = false;
		}

		Apply( false );
	}

	void Apply( bool force )
	{
		if ( !force && MathF.Abs( Level - applied ) < 0.001f ) return;
		applied = Level;

		// The shader saturates the scale, so levels above 1 go through the brightness exponent (2^b) instead.
		var level = MathF.Max( 0f, Level ) * EmissionGain;
		foreach ( var (copy, _) in glowing )
		{
			copy.Set( "g_flSelfIllumScale", level <= 0.0001f ? 0f : 1f );
			copy.Set( "g_flSelfIllumBrightness", MathF.Log2( MathF.Max( 0.0001f, level ) ) );
		}
	}
}
