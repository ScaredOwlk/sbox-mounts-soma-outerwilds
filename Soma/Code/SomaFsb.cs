using System;

namespace Soma;

enum SomaAudioFormat { Pcm, Mp3, Ogg }

/// <summary>One sample inside an FSB bank.</summary>
sealed class SomaFsbSample
{
	public string Name;
	public int Offset;
	public int Length; // bytes
	public int LengthSamples;
	public int LoopStart;
	public int LoopEnd;
	public uint Mode;
	public int Rate;
	public int Channels;
	public uint VorbisSetup;
}

/// <summary>
/// FMOD sample bank (FSB4 or FSB5). MPEG is handed back as a clean MP3 stream, Vorbis as an
/// .ogg file, and IMA ADPCM and PCM as 16-bit PCM.
/// </summary>
sealed class SomaFsb
{
	const uint HeaderBasic = 0x02;
	const uint ModeBits8 = 0x08;
	const uint ModeMpeg = 0x200;
	const uint ModeImaAdpcm = 0x400000;
	const uint ModeVorbis = 0x10000000; // our own marker, FSB5 says this per bank
	const uint ModeUnsupported = 0x800000 | 0x01000000 | 0x02000000; // VAG, XMA, GameCube ADPCM

	public List<SomaFsbSample> Samples { get; } = [];
	readonly byte[] data;

	/// <summary>Set when the bank's codec is one we can't decode.</summary>
	readonly string unsupported;

	public SomaFsb( byte[] bytes )
	{
		data = bytes;
		if ( data.Length >= 64 && data[0] == 'F' && data[1] == 'S' && data[2] == 'B' && data[3] == '5' )
		{
			unsupported = ReadFsb5();
			return;
		}

		if ( data.Length < 48 || data[0] != 'F' || data[1] != 'S' || data[2] != 'B' || data[3] != '4' )
		{
			var magic = data.Length >= 4 ? $"{data[0]:X2} {data[1]:X2} {data[2]:X2} {data[3]:X2}" : "too short";
			throw new InvalidDataException( $"Not an FSB4 or FSB5 bank (starts with {magic}; it may be encrypted)" );
		}

		var count = I32( 4 );
		var headersSize = I32( 8 );
		var flags = (uint)I32( 20 );

		var at = 48;
		var offset = 48 + headersSize;
		SomaFsbSample first = null;

		for ( int i = 0; i < count; i++ )
		{
			SomaFsbSample s;
			if ( i > 0 && (flags & HeaderBasic) != 0 )
			{
				s = new SomaFsbSample
				{
					Name = $"{first.Name}_{i}",
					LengthSamples = I32( at ),
					Length = I32( at + 4 ),
					Mode = first.Mode,
					Rate = first.Rate,
					Channels = first.Channels,
				};
				at += 8;
			}
			else
			{
				var size = U16( at );
				if ( size < 80 ) throw new InvalidDataException( $"Bad FSB sample header {i}" );

				var end = 0;
				while ( end < 30 && data[at + 2 + end] != 0 ) end++;

				s = new SomaFsbSample
				{
					Name = System.Text.Encoding.UTF8.GetString( data, at + 2, end ),
					LengthSamples = I32( at + 32 ),
					Length = I32( at + 36 ),
					LoopStart = I32( at + 40 ),
					LoopEnd = I32( at + 44 ),
					Mode = (uint)I32( at + 48 ),
					Rate = I32( at + 52 ),
					Channels = Math.Max( 1, (int)U16( at + 62 ) ),
				};
				at += size;
				first ??= s;
			}

			// Some banks pad MPEG samples to 16 or 32 bytes without counting it in the length.
			if ( (s.Mode & ModeMpeg) != 0 && !IsFrame( offset ) )
			{
				var start = 48 + headersSize;
				foreach ( var align in new[] { 16, 32 } )
				{
					var aligned = start + (offset - start + align - 1) / align * align;
					if ( !IsFrame( aligned ) ) continue;
					offset = aligned;
					break;
				}
			}

			s.Offset = offset;
			s.Length = Math.Clamp( s.Length, 0, Math.Max( 0, data.Length - offset ) );
			offset += s.Length;
			Samples.Add( s );
		}
	}

	/// <summary>Read the FSB5 headers. Returns the codec's name if we can't decode it.</summary>
	string ReadFsb5()
	{
		var version = I32( 4 );
		var count = I32( 8 );
		var headersSize = I32( 12 );
		var namesSize = I32( 16 );
		var dataSize = I32( 20 );
		var codec = I32( 24 );

		var at = version == 0 ? 64 : 60;
		var names = at + headersSize;
		var start = names + namesSize;
		int[] rates = [4000, 8000, 11000, 11025, 16000, 22050, 24000, 32000, 44100, 48000, 96000];
		int[] channelCounts = [1, 2, 6, 8];

		var mode = codec switch { 1 => ModeBits8, 7 => ModeImaAdpcm, 11 => ModeMpeg, 15 => ModeVorbis, _ => 0u };

		for ( int i = 0; i < count; i++ )
		{
			var bits = (ulong)(uint)I32( at ) | (ulong)(uint)I32( at + 4 ) << 32;
			at += 8;

			var rate = (int)(bits >> 1 & 0xF);
			var s = new SomaFsbSample
			{
				Name = $"sample_{i}",
				Mode = mode,
				Rate = rate < rates.Length ? rates[rate] : 44100,
				Channels = channelCounts[(int)(bits >> 5 & 3)],
				Offset = start + (int)(bits >> 7 & 0x7FFFFFF) * 32,
				LengthSamples = (int)(bits >> 34),
			};

			// Optional chunks override the basics.
			var more = (bits & 1) != 0;
			while ( more )
			{
				var chunk = (uint)I32( at );
				more = (chunk & 1) != 0;
				var size = (int)(chunk >> 1 & 0xFFFFFF);
				var type = chunk >> 25;
				at += 4;

				if ( type == 1 ) s.Channels = data[at];
				else if ( type == 2 ) s.Rate = I32( at );
				else if ( type == 3 ) { s.LoopStart = I32( at ); s.LoopEnd = I32( at + 4 ); }
				else if ( type == 11 ) s.VorbisSetup = (uint)I32( at );
				at += size;
			}

			Samples.Add( s );
		}

		for ( int i = 0; i < Samples.Count; i++ )
		{
			var s = Samples[i];
			var next = i + 1 < Samples.Count ? Samples[i + 1].Offset : start + dataSize;
			s.Length = Math.Clamp( next - s.Offset, 0, Math.Max( 0, data.Length - s.Offset ) );

			if ( namesSize <= 0 ) continue;
			var from = names + I32( names + i * 4 );
			var to = from;
			while ( to < data.Length && data[to] != 0 ) to++;
			s.Name = System.Text.Encoding.UTF8.GetString( data, from, to - from );
		}

		return codec is 1 or 2 or 7 or 11 or 15 ? null : $"FSB5 codec {codec}";
	}

	/// <summary>Get a sample as an MP3 stream, an Ogg file or interleaved 16-bit PCM.</summary>
	public byte[] Decode( SomaFsbSample s, out SomaAudioFormat format )
	{
		if ( unsupported != null ) throw new InvalidDataException( $"{unsupported} audio can't be decoded yet" );
		format = (s.Mode & ModeMpeg) != 0 ? SomaAudioFormat.Mp3 : (s.Mode & ModeVorbis) != 0 ? SomaAudioFormat.Ogg : SomaAudioFormat.Pcm;
		if ( format == SomaAudioFormat.Mp3 ) return CleanMpeg( s );
		if ( format == SomaAudioFormat.Ogg )
			return SomaVorbis.ToOgg( data.AsSpan( s.Offset, s.Length ), s.Channels, s.Rate, s.LengthSamples, s.VorbisSetup );
		if ( (s.Mode & ModeUnsupported) != 0 ) throw new InvalidDataException( $"Unsupported codec (mode 0x{s.Mode:X})" );
		if ( (s.Mode & ModeImaAdpcm) != 0 ) return DecodeIma( s );

		if ( (s.Mode & ModeBits8) != 0 )
		{
			var wide = new byte[s.Length * 2];
			for ( int i = 0; i < s.Length; i++ ) wide[i * 2 + 1] = data[s.Offset + i];
			return wide;
		}

		return data.AsSpan( s.Offset, s.Length & ~1 ).ToArray();
	}

	// ---------------------------------------------------------------- MPEG

	/// <summary>Copy whole frames only, dropping the padding FMOD puts between them.</summary>
	byte[] CleanMpeg( SomaFsbSample s )
	{
		var output = new MemoryStream();
		var at = s.Offset;
		var end = s.Offset + s.Length;

		while ( at + 4 <= end )
		{
			var length = FrameLength( at );
			if ( length <= 0 ) { at++; continue; }
			output.Write( data, at, Math.Min( length, end - at ) );
			at += length;
		}

		if ( output.Length == 0 ) throw new InvalidDataException( "No MPEG frames found" );
		return output.ToArray();
	}

	bool IsFrame( int at ) => at + 4 <= data.Length && FrameLength( at ) > 0;

	int FrameLength( int at )
	{
		if ( data[at] != 0xFF || (data[at + 1] & 0xE0) != 0xE0 ) return 0;

		var version = (data[at + 1] >> 3) & 3; // 3 = MPEG1, 2 = MPEG2, 0 = MPEG2.5
		var layer = (data[at + 1] >> 1) & 3;   // 1 = III, 2 = II, 3 = I
		var bitrateIndex = data[at + 2] >> 4;
		var rateIndex = (data[at + 2] >> 2) & 3;
		var padding = (data[at + 2] >> 1) & 1;
		if ( version == 1 || layer is 0 or 3 || bitrateIndex is 0 or 15 || rateIndex == 3 ) return 0;

		var mpeg1 = version == 3;
		int[] table = !mpeg1 ? [0, 8, 16, 24, 32, 40, 48, 56, 64, 80, 96, 112, 128, 144, 160]
			: layer == 2 ? [0, 32, 48, 56, 64, 80, 96, 112, 128, 160, 192, 224, 256, 320, 384]
			: [0, 32, 40, 48, 56, 64, 80, 96, 112, 128, 160, 192, 224, 256, 320];

		var rate = new[] { 44100, 48000, 32000 }[rateIndex] >> (mpeg1 ? 0 : version == 2 ? 1 : 2);
		var coefficient = layer == 1 && !mpeg1 ? 72 : 144;
		return coefficient * table[bitrateIndex] * 1000 / rate + padding;
	}

	// ---------------------------------------------------------------- IMA ADPCM

	static readonly int[] IndexTable = [-1, -1, -1, -1, 2, 4, 6, 8, -1, -1, -1, -1, 2, 4, 6, 8];

	static readonly int[] StepTable =
	[
		7, 8, 9, 10, 11, 12, 13, 14, 16, 17, 19, 21, 23, 25, 28, 31, 34, 37, 41, 45, 50, 55, 60, 66, 73, 80, 88, 97, 107,
		118, 130, 143, 157, 173, 190, 209, 230, 253, 279, 307, 337, 371, 408, 449, 494, 544, 598, 658, 724, 796, 876, 963,
		1060, 1166, 1282, 1411, 1552, 1707, 1878, 2066, 2272, 2499, 2749, 3024, 3327, 3660, 4026, 4428, 4871, 5358, 5894,
		6484, 7132, 7845, 8630, 9493, 10442, 11487, 12635, 13899, 15289, 16818, 18500, 20350, 22385, 24623, 27086, 29794, 32767
	];

	/// <summary>Xbox style blocks: 36 bytes per channel giving 64 samples, channels interleaved 4 bytes at a time.</summary>
	byte[] DecodeIma( SomaFsbSample s )
	{
		var channels = s.Channels;
		var block = 36 * channels;
		var blocks = s.Length / block;
		var output = new byte[blocks * 64 * channels * 2];

		for ( int b = 0; b < blocks; b++ )
		{
			var start = s.Offset + b * block;
			for ( int c = 0; c < channels; c++ )
			{
				int predictor = (short)U16( start + c * 4 );
				var index = Math.Clamp( (int)data[start + c * 4 + 2], 0, 88 );

				for ( int n = 0; n < 64; n++ )
				{
					var value = data[start + 4 * channels + n / 8 * 4 * channels + c * 4 + n % 8 / 2];
					var nibble = (n & 1) == 0 ? value & 0x0F : value >> 4;

					var step = StepTable[index];
					var diff = step >> 3;
					if ( (nibble & 1) != 0 ) diff += step >> 2;
					if ( (nibble & 2) != 0 ) diff += step >> 1;
					if ( (nibble & 4) != 0 ) diff += step;
					predictor = Math.Clamp( (nibble & 8) != 0 ? predictor - diff : predictor + diff, short.MinValue, short.MaxValue );
					index = Math.Clamp( index + IndexTable[nibble], 0, 88 );

					var o = ((b * 64 + n) * channels + c) * 2;
					output[o] = (byte)predictor;
					output[o + 1] = (byte)(predictor >> 8);
				}
			}
		}

		return output;
	}

	ushort U16( int at ) => (ushort)(data[at] | data[at + 1] << 8);
	int I32( int at ) => data[at] | data[at + 1] << 8 | data[at + 2] << 16 | data[at + 3] << 24;
}
