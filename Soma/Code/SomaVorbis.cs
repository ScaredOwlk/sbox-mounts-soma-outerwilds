using System;
using System.IO.Compression;

namespace Soma;

/// <summary>
/// FSB5 Vorbis samples are bare packets (each with a 16-bit length) and no headers. This wraps them back up
/// as an ordinary .ogg file the engine can load.
/// </summary>
static class SomaVorbis
{
	const int ShortBlock = 256, LongBlock = 2048;

	static Dictionary<uint, byte[]> setups;

	public static byte[] ToOgg( ReadOnlySpan<byte> packets, int channels, int rate, int lengthSamples, uint setupId )
	{
		setups ??= LoadSetups();
		if ( !setups.TryGetValue( setupId, out var setup ) )
			throw new InvalidDataException( $"Unknown Vorbis setup header {setupId:X8}" );

		var ogg = new OggWriter();

		var id = new byte[30];
		id[0] = 1;
		"vorbis"u8.CopyTo( id.AsSpan( 1 ) );
		id[11] = (byte)channels;
		BitConverter.GetBytes( rate ).CopyTo( id, 12 );
		id[28] = 0xB8; // block sizes 256 and 2048, as powers of two
		id[29] = 1;    // framing bit
		ogg.Add( id, 0 );
		ogg.Flush();

		var vendor = "soma"u8;
		var comment = new byte[7 + 4 + vendor.Length + 4 + 1];
		comment[0] = 3;
		"vorbis"u8.CopyTo( comment.AsSpan( 1 ) );
		comment[7] = (byte)vendor.Length;
		vendor.CopyTo( comment.AsSpan( 11 ) );
		comment[^1] = 1;
		ogg.Add( comment, 0 );
		ogg.Add( setup, 0 );
		ogg.Flush();

		var at = 0;
		var previous = 0;
		long granule = 0;
		byte[] held = null;
		long heldGranule = 0;

		while ( at + 2 <= packets.Length )
		{
			var size = packets[at] | packets[at + 1] << 8;
			at += 2;
			if ( size == 0 || at + size > packets.Length ) break;

			var packet = packets.Slice( at, size ).ToArray();
			at += size;

			// The second bit picks the mode: these headers all use mode 0 for short and 1 for long blocks.
			var block = (packet[0] & 2) != 0 ? LongBlock : ShortBlock;
			if ( previous != 0 ) granule += (previous + block) / 4;
			previous = block;

			if ( held != null ) ogg.Add( held, heldGranule );
			held = packet;
			heldGranule = granule;
		}

		if ( held == null ) throw new InvalidDataException( "No Vorbis packets" );

		// The last granule position trims the decoder's output to the real length.
		if ( lengthSamples > 0 && lengthSamples < heldGranule ) heldGranule = lengthSamples;
		ogg.Add( held, heldGranule );
		return ogg.Finish();
	}

	static Dictionary<uint, byte[]> LoadSetups()
	{
		using var source = new MemoryStream( Convert.FromBase64String( string.Concat( SomaVorbisHeaders.Data ) ) );
		using var inflate = new DeflateStream( source, CompressionMode.Decompress );
		var all = new MemoryStream();
		inflate.CopyTo( all );

		var data = all.ToArray();
		var result = new Dictionary<uint, byte[]>();
		for ( var at = 0; at + 6 <= data.Length; )
		{
			var id = BitConverter.ToUInt32( data, at );
			var length = BitConverter.ToUInt16( data, at + 4 );
			result[id] = data.AsSpan( at + 6, length ).ToArray();
			at += 6 + length;
		}
		return result;
	}

	/// <summary>Just enough of the Ogg container: one stream, whole packets per page.</summary>
	sealed class OggWriter
	{
		static readonly uint[] Table = MakeTable();

		readonly MemoryStream output = new();
		readonly MemoryStream body = new();
		readonly List<byte> lacing = [];
		long granule;
		int sequence;

		public void Add( byte[] packet, long endGranule )
		{
			var segments = packet.Length / 255 + 1;
			if ( lacing.Count + segments > 255 || body.Length > 4096 ) Flush();

			for ( var left = packet.Length; ; left -= 255 )
			{
				lacing.Add( (byte)Math.Min( left, 255 ) );
				if ( left < 255 ) break;
			}

			body.Write( packet, 0, packet.Length );
			granule = endGranule;
		}

		public void Flush( bool last = false )
		{
			if ( lacing.Count == 0 ) return;

			var page = new byte[27 + lacing.Count + body.Length];
			"OggS"u8.CopyTo( page );
			page[5] = (byte)((sequence == 0 ? 2 : 0) | (last ? 4 : 0));
			BitConverter.GetBytes( granule ).CopyTo( page, 6 );
			BitConverter.GetBytes( 1 ).CopyTo( page, 14 ); // stream serial number
			BitConverter.GetBytes( sequence++ ).CopyTo( page, 18 );
			page[26] = (byte)lacing.Count;
			lacing.CopyTo( page, 27 );
			body.ToArray().CopyTo( page, 27 + lacing.Count );

			uint crc = 0;
			foreach ( var b in page ) crc = (crc << 8) ^ Table[(crc >> 24) ^ b];
			BitConverter.GetBytes( crc ).CopyTo( page, 22 );

			output.Write( page, 0, page.Length );
			lacing.Clear();
			body.SetLength( 0 );
		}

		public byte[] Finish()
		{
			Flush( true );
			return output.ToArray();
		}

		static uint[] MakeTable()
		{
			var table = new uint[256];
			for ( uint i = 0; i < 256; i++ )
			{
				var crc = i << 24;
				for ( var bit = 0; bit < 8; bit++ )
					crc = (crc & 0x80000000) != 0 ? (crc << 1) ^ 0x04C11DB7 : crc << 1;
				table[i] = crc;
			}
			return table;
		}
	}
}
