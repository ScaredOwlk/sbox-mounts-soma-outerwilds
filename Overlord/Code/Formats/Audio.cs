// Sound records and WAVE data. Layout from TowerHeart (MIT), formats/audio and guide/sound-video.md.
using System;
using System.IO;
using System.Text;

namespace OverlordMount.Formats;

/// <summary>A sound ready to play: 16 bit PCM, or an MP3 file handed on as it is.</summary>
public sealed class Clip
{
	public byte[] Data = Array.Empty<byte>();
	public bool Mp3;
	public int Channels = 1, Rate = 44100;
	/// <summary>Loop in frames, from the wave file's "smpl" chunk; -1 when it has none.</summary>
	public int LoopStart = -1, LoopEnd;
}

public static class Audio
{
	/// <summary>The audio file a sound record carries (field 1, entry 31).</summary>
	public static byte[] Stored( Asset asset )
	{
		var (s, f) = Pack.Load( asset );
		var payload = s.List( f.Find( 1 ) );
		if ( payload?.Find( 31 ) is not { Size: > 12 } data ) throw new InvalidDataException( $"{asset.Name}: no audio" );
		return s.Bytes( data );
	}

	public static Clip Decode( byte[] file )
	{
		if ( file.Length < 12 || Encoding.ASCII.GetString( file, 0, 4 ) != "RIFF" ) return new() { Data = file, Mp3 = true };
		var clip = new Clip();
		int format = 1, bits = 16, align = 0;
		ReadOnlySpan<byte> pcm = default;
		for ( int at = 12; at + 8 <= file.Length; )
		{
			var id = Encoding.ASCII.GetString( file, at, 4 );
			int size = BitConverter.ToInt32( file, at + 4 );
			if ( size < 0 || size > file.Length - at - 8 ) size = file.Length - at - 8;
			int body = at + 8;
			if ( id == "fmt " && size >= 16 )
			{
				format = BitConverter.ToUInt16( file, body );
				clip.Channels = BitConverter.ToUInt16( file, body + 2 );
				clip.Rate = BitConverter.ToInt32( file, body + 4 );
				align = BitConverter.ToUInt16( file, body + 12 );
				bits = BitConverter.ToUInt16( file, body + 14 );
			}
			else if ( id == "data" ) pcm = file.AsSpan( body, size );
			else if ( id == "smpl" && size >= 60 && BitConverter.ToInt32( file, body + 28 ) > 0 )
			{
				clip.LoopStart = BitConverter.ToInt32( file, body + 44 );
				clip.LoopEnd = BitConverter.ToInt32( file, body + 48 ) + 1;
			}
			at = body + size + (size & 1);
		}
		if ( clip.Channels is < 1 or > 2 || pcm.IsEmpty ) throw new InvalidDataException( "Unreadable wave file" );
		if ( format == 0x11 ) clip.Data = Ima( pcm, clip.Channels, align );
		else if ( format == 1 && bits == 16 ) clip.Data = pcm.ToArray();
		else if ( format == 1 && bits == 8 )
		{
			clip.Data = new byte[pcm.Length * 2];
			for ( int i = 0; i < pcm.Length; i++ ) clip.Data[i * 2 + 1] = (byte)(pcm[i] - 128);
		}
		else throw new InvalidDataException( $"Wave format {format} with {bits} bits" );
		int frames = clip.Data.Length / (2 * clip.Channels);
		if ( clip.LoopStart >= 0 ) clip.LoopEnd = Math.Min( clip.LoopEnd, frames );
		return clip;
	}

	static readonly int[] IndexSteps = { -1, -1, -1, -1, 2, 4, 6, 8 };
	static readonly int[] Steps =
	{
		7, 8, 9, 10, 11, 12, 13, 14, 16, 17, 19, 21, 23, 25, 28, 31, 34, 37, 41, 45, 50, 55, 60, 66, 73, 80, 88, 97, 107, 118, 130, 143,
		157, 173, 190, 209, 230, 253, 279, 307, 337, 371, 408, 449, 494, 544, 598, 658, 724, 796, 876, 963, 1060, 1166, 1282, 1411,
		1552, 1707, 1878, 2066, 2272, 2499, 2749, 3024, 3327, 3660, 4026, 4428, 4871, 5358, 5894, 6484, 7132, 7845, 8630, 9493, 10442,
		11487, 12635, 13899, 15289, 16818, 18500, 20350, 22385, 24623, 27086, 29794, 32767
	};

	/// <summary>Microsoft IMA ADPCM blocks to 16 bit PCM. The engine reads the other ADPCM only.</summary>
	static byte[] Ima( ReadOnlySpan<byte> data, int channels, int align )
	{
		if ( align <= 4 * channels ) throw new InvalidDataException( "Bad ADPCM block size" );
		var output = new MemoryStream();
		Span<int> value = stackalloc int[2];
		Span<int> index = stackalloc int[2];
		for ( int block = 0; block < data.Length; block += align )
		{
			var chunk = data.Slice( block, Math.Min( align, data.Length - block ) );
			if ( chunk.Length < 4 * channels ) break;
			int samples = 1 + (chunk.Length - 4 * channels) * 2 / channels;
			var frames = new short[samples * channels];
			for ( int c = 0; c < channels; c++ )
			{
				value[c] = (short)(chunk[c * 4] | chunk[c * 4 + 1] << 8);
				index[c] = Math.Clamp( (int)chunk[c * 4 + 2], 0, 88 );
				frames[c] = (short)value[c];
			}
			// Each channel takes four bytes (eight samples) in turn.
			int at = 4 * channels;
			for ( int first = 1; at + 4 * channels <= chunk.Length; first += 8 )
				for ( int c = 0; c < channels; c++, at += 4 )
					for ( int n = 0; n < 8; n++ )
					{
						int nibble = (chunk[at + n / 2] >> ((n & 1) * 4)) & 15;
						int step = Steps[index[c]];
						int delta = step >> 3;
						if ( (nibble & 4) != 0 ) delta += step;
						if ( (nibble & 2) != 0 ) delta += step >> 1;
						if ( (nibble & 1) != 0 ) delta += step >> 2;
						value[c] = Math.Clamp( value[c] + ((nibble & 8) != 0 ? -delta : delta), short.MinValue, short.MaxValue );
						index[c] = Math.Clamp( index[c] + IndexSteps[nibble & 7], 0, 88 );
						if ( first + n < samples ) frames[(first + n) * channels + c] = (short)value[c];
					}
			foreach ( var sample in frames )
			{
				output.WriteByte( (byte)sample );
				output.WriteByte( (byte)(sample >> 8) );
			}
		}
		return output.ToArray();
	}
}
