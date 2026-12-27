using System.Buffers.Binary;

namespace Unity;

/// <summary>Unity 2019 and later AudioClips reference a single-sample FSB5 bank.</summary>
internal static class AudioData
{
	// Unity's compression formats, then FMOD's codecs.
	const int Pcm = 0, Vorbis = 1, Adpcm = 2;
	const int FsbPcm16 = 2, FsbAdpcm = 7, FsbVorbis = 15;

	public static bool CanDecode( ObjectReader header )
	{
		header.Skip( 32 ); // settings
		header.SkipBytes(); // streaming resource
		header.Skip( 16 ); // offset, size
		return header.Int32() is Pcm or Vorbis or Adpcm;
	}

	public static SoundFile Load( UnityData game, ObjectRef asset, string path )
	{
		var reader = asset.Open();
		reader.SkipBytes();
		reader.Skip( 4 ); // load type
		int channels = reader.Int32();
		uint rate = reader.UInt32();
		int bits = reader.Int32();
		reader.Skip( 16 ); // length, load flags, subsound, flags
		var source = reader.String();
		var bank = game.Read( source, reader.Int64(), checked((int)reader.Int64()) ).AsSpan();

		static int Int32( ReadOnlySpan<byte> data ) => BinaryPrimitives.ReadInt32LittleEndian( data );

		if ( bank.Length < 68 || !bank.StartsWith( "FSB5"u8 ) || Int32( bank[4..] ) != 1 || Int32( bank[8..] ) != 1 )
			throw new InvalidDataException( $"Expected a single sample in {source}." );
		if ( rate == 0 || channels is not (1 or 2) )
			throw new InvalidDataException( $"Invalid format in {source}." );

		int codec = Int32( bank[24..] );
		var sample = bank.Slice( 60, Int32( bank[12..] ) );
		var data = bank.Slice( checked(60 + sample.Length + Int32( bank[16..] )), Int32( bank[20..] ) );
		ulong header = BinaryPrimitives.ReadUInt64LittleEndian( sample );
		sample = sample[8..];
		int loopStart = -1, loopEnd = -1;
		uint setup = 0;
		// The files are named after their clips, and a loop says so.
		bool loops = path.Contains( "Loop", StringComparison.OrdinalIgnoreCase ) || path.Contains( "_LP", StringComparison.OrdinalIgnoreCase );
		for ( bool more = (header & 1) != 0; more; )
		{
			uint chunk = (uint)Int32( sample );
			more = (chunk & 1) != 0;
			int length = (int)(chunk >> 1 & 0xFFFFFF);
			if ( chunk >> 25 == 3 ) // loop points in samples
				(loopStart, loopEnd) = (Int32( sample[4..] ), Int32( sample[8..] ));
			else if ( chunk >> 25 == 11 ) // checksum of the Vorbis setup header
				setup = (uint)Int32( sample[4..] );
			sample = sample[(4 + length)..];
		}

		data = data[checked((int)(header >> 7 & 0x7FFFFFF) * 32)..];
		int samples = checked((int)(header >> 34));
		if ( codec == FsbVorbis )
			return SoundFile.FromOgg( path, VorbisOgg.Build( data, setup, channels, rate, samples ), new SoundFile.LoadOptions { Loop = loops } );

		Span<byte> pcm = codec switch
		{
			FsbPcm16 when bits == 16 => data[..checked(samples * channels * 2)],
			FsbAdpcm => DecodeAdpcm( data, channels, samples ),
			_ => throw new NotSupportedException( $"Unsupported audio codec {codec} in {source}." )
		};
		var options = new SoundFile.PcmOptions { Channels = channels, Rate = rate, Bits = 16, Loop = loops };
		if ( loopEnd > 0 ) (options.LoopStart, options.LoopEnd) = (loopStart, loopEnd);
		return SoundFile.FromPcm( path, pcm, options );
	}

	static readonly int[] stepChanges = [-1, -1, -1, -1, 2, 4, 6, 8];
	static readonly int[] steps = [7, 8, 9, 10, 11, 12, 13, 14, 16, 17, 19, 21, 23, 25, 28, 31, 34, 37, 41, 45, 50, 55, 60, 66, 73, 80, 88, 97, 107, 118, 130, 143,
		157, 173, 190, 209, 230, 253, 279, 307, 337, 371, 408, 449, 494, 544, 598, 658, 724, 796, 876, 963, 1060, 1166, 1282, 1411, 1552, 1707, 1878, 2066, 2272, 2499,
		2749, 3024, 3327, 3660, 4026, 4428, 4871, 5358, 5894, 6484, 7132, 7845, 8630, 9493, 10442, 11487, 12635, 13899, 15289, 16818, 18500, 20350, 22385, 24623, 27086, 29794, 32767];

	/// <summary>Xbox ADPCM: blocks of 64 samples, with a 4 byte header for each channel and then 4 bytes of each in turn.</summary>
	static byte[] DecodeAdpcm( ReadOnlySpan<byte> data, int channels, int samples )
	{
		var pcm = new byte[checked(samples * channels * 2)];
		int blocks = Math.Min( (samples + 63) / 64, data.Length / (36 * channels) );
		for ( int block = 0; block < blocks; block++ )
		{
			var source = data.Slice( block * 36 * channels, 36 * channels );
			for ( int channel = 0; channel < channels; channel++ )
			{
				int value = BinaryPrimitives.ReadInt16LittleEndian( source[(channel * 4)..] );
				int index = Math.Clamp( (int)source[channel * 4 + 2], 0, 88 );
				for ( int i = 0; i < 64 && block * 64 + i < samples; i++ )
				{
					int packed = source[channels * 4 + i / 8 * 4 * channels + channel * 4 + i % 8 / 2];
					int nibble = i % 2 == 0 ? packed & 15 : packed >> 4;
					int step = steps[index], change = step >> 3;
					if ( (nibble & 4) != 0 ) change += step;
					if ( (nibble & 2) != 0 ) change += step >> 1;
					if ( (nibble & 1) != 0 ) change += step >> 2;
					value = Math.Clamp( (nibble & 8) != 0 ? value - change : value + change, short.MinValue, short.MaxValue );
					index = Math.Clamp( index + stepChanges[nibble & 7], 0, 88 );
					BinaryPrimitives.WriteInt16LittleEndian( pcm.AsSpan( ((block * 64 + i) * channels + channel) * 2 ), (short)value );
				}
			}
		}
		return pcm;
	}
}
