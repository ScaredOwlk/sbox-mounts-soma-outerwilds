using System.Buffers.Binary;
using System.IO.Compression;

namespace Unity;

/// <summary>Puts the bare Vorbis packets of an FSB5 bank back into an Ogg stream, which the engine can decode.</summary>
internal static class VorbisOgg
{
	static readonly Lazy<Dictionary<uint, (int Short, int Long, byte[] Header)>> setups = new( ReadSetups );

	static Dictionary<uint, (int, int, byte[])> ReadSetups()
	{
		using var packed = new MemoryStream( Convert.FromBase64String( string.Concat( VorbisSetups.Data ) ) );
		using var stream = new DeflateStream( packed, CompressionMode.Decompress );
		using var data = new MemoryStream();
		stream.CopyTo( data );
		data.Position = 0;
		using var reader = new BinaryReader( data );
		var result = new Dictionary<uint, (int, int, byte[])>();
		while ( data.Position < data.Length )
		{
			uint checksum = reader.ReadUInt32();
			int small = reader.ReadByte(), big = reader.ReadByte();
			result[checksum] = (small, big, reader.ReadBytes( reader.ReadUInt16() ));
		}
		return result;
	}

	/// <param name="bank">The sample's data: packets that each follow their 16 bit length.</param>
	public static byte[] Build( ReadOnlySpan<byte> bank, uint checksum, int channels, uint rate, long samples )
	{
		if ( !setups.Value.TryGetValue( checksum, out var setup ) )
			throw new NotSupportedException( $"Unknown Vorbis setup {checksum}." );

		var ogg = new MemoryStream();
		int page = 0;

		var id = new byte[30];
		"\u0001vorbis"u8.CopyTo( id );
		id[11] = (byte)channels;
		BinaryPrimitives.WriteUInt32LittleEndian( id.AsSpan( 12 ), rate );
		id[28] = (byte)(setup.Short | setup.Long << 4);
		id[29] = 1;
		Page( ogg, id, 0, 2, page++ );
		// No vendor and no comments.
		Page( ogg, [3, (byte)'v', (byte)'o', (byte)'r', (byte)'b', (byte)'i', (byte)'s', 0, 0, 0, 0, 0, 0, 0, 0, 1], 0, 0, page++ );
		Page( ogg, setup.Header, 0, 0, page++ );

		long granule = 0;
		int previous = 0;
		while ( bank.Length >= 2 )
		{
			int length = BinaryPrimitives.ReadUInt16LittleEndian( bank );
			if ( length == 0 || length > bank.Length - 2 ) break;
			var packet = bank.Slice( 2, length );
			bank = bank[(2 + length)..];
			bool last = bank.Length < 2 || BinaryPrimitives.ReadUInt16LittleEndian( bank ) is var next && (next == 0 || next > bank.Length - 2);

			// libvorbis has two modes, the short blocks and the long, chosen by the bit after the packet type.
			int size = 1 << ((packet[0] & 2) == 0 ? setup.Short : setup.Long);
			if ( previous > 0 ) granule += (previous + size) / 4;
			previous = size;
			Page( ogg, packet, last ? Math.Min( granule, samples ) : granule, last ? 4 : 0, page++ );
		}
		return ogg.ToArray();
	}

	/// <summary>One page for each packet.</summary>
	static void Page( MemoryStream ogg, ReadOnlySpan<byte> packet, long granule, int type, int number )
	{
		int segments = packet.Length / 255 + 1;
		var page = new byte[27 + segments + packet.Length];
		"OggS"u8.CopyTo( page );
		page[5] = (byte)type;
		BinaryPrimitives.WriteInt64LittleEndian( page.AsSpan( 6 ), granule );
		BinaryPrimitives.WriteInt32LittleEndian( page.AsSpan( 14 ), 1 ); // stream serial
		BinaryPrimitives.WriteInt32LittleEndian( page.AsSpan( 18 ), number );
		page[26] = (byte)segments;
		for ( int i = 0; i < segments - 1; i++ ) page[27 + i] = 255;
		page[26 + segments] = (byte)(packet.Length % 255);
		packet.CopyTo( page.AsSpan( 27 + segments ) );

		uint crc = 0;
		foreach ( var value in page )
		{
			crc ^= (uint)value << 24;
			for ( int bit = 0; bit < 8; bit++ ) crc = (crc & 0x80000000) != 0 ? crc << 1 ^ 0x04C11DB7 : crc << 1;
		}
		BinaryPrimitives.WriteUInt32LittleEndian( page.AsSpan( 22 ), crc );
		ogg.Write( page );
	}
}
