using System;
namespace Soma.Maps;

/// <summary>A looping sound placed in a map. Soundscapes can fade it in and out through <see cref="TargetLevel"/>.</summary>
public sealed class SomaMapSound : Component
{
	[Property] public string Event { get; set; }
	/// <summary>Metres, used if the FMOD project doesn't give one.</summary>
	[Property] public float Range { get; set; } = 10f;
	[Property] public float Volume { get; set; } = 1f;

	/// <summary>0 to 1. Where the sound is fading to, set by the soundscape the player is in.</summary>
	public float TargetLevel { get; set; } = 1f;
	public float FadeTime { get; set; } = 1f;
	float level = 1f;

	SoundHandle handle;
	float baseVolume;
	TimeUntil retry;

	protected override void OnUpdate()
	{
		level = level.Approach( TargetLevel, Time.Delta / MathF.Max( 0.05f, FadeTime ) );

		if ( level <= 0.001f )
		{
			// Silent: don't keep a voice running for it.
			if ( handle.IsValid() ) handle.Stop( 0.1f );
			handle = null;
			return;
		}

		if ( handle.IsValid() && !handle.IsStopped )
		{
			handle.Volume = baseVolume * level;
			return;
		}

		if ( !retry ) return;

		retry = 2f;
		handle = SomaAudio.PlayAt( Event, WorldPosition, Volume, loop: true, range: Range );
		if ( handle.IsValid() ) { baseVolume = handle.Volume; handle.Volume = baseVolume * level; }
	}

	protected override void OnDisabled()
	{
		if ( handle.IsValid() ) handle.Stop( 0.2f );
		handle = null;
		retry = 0f;
	}
}
