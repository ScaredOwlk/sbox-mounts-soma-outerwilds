namespace OverlordMount;

/// <summary>A sound record (effect or minion voice) or a spoken line lying loose on disk.</summary>
internal sealed class SoundLoader( Func<byte[]> read ) : ResourceLoader<OverlordBaseMount>
{
	protected override object Load()
	{
		var clip = Audio.Decode( read() );
		if ( clip.Mp3 ) return SoundFile.FromMp3( Path, clip.Data );
		var options = new SoundFile.PcmOptions { Channels = clip.Channels, Rate = (uint)clip.Rate, Bits = 16, LoopStart = clip.LoopStart, LoopEnd = clip.LoopStart >= 0 ? clip.LoopEnd : 0 };
		return SoundFile.FromPcm( Path, clip.Data, options );
	}
}

/// <summary>A sound action as a sound event: one of its sounds, picked at random.</summary>
internal sealed class ActionLoader( Asset asset ) : ResourceLoader<OverlordBaseMount>
{
	protected override object Load() => Host.SoundEventFor( Actions.Action( asset ) );
}

