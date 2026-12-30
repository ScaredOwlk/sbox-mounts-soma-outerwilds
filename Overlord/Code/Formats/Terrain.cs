using System;
using System.IO;

namespace OverlordMount.Formats;

/// <summary>A map's ground textures: a 4 x 4 atlas of tiles and four cliff sides.</summary>
public sealed class GroundSet
{
	public Asset Atlas, AtlasNormal;
	public readonly Asset[] Side = new Asset[4], SideNormal = new Asset[4];

	/// <summary>The set sits in the pack named by the high bits of its global id.</summary>
	public static GroundSet Find( Library library, uint id )
	{
		if ( id == 0 ) return null;
		foreach ( var pack in library.Packs )
		{
			if ( pack.Id != id >> 22 ) continue;
			using var s = pack.Open();
			foreach ( var asset in pack.Objects )
			{
				if ( asset.Flag != 0x0400007E ) continue;
				var (_, f) = s.Record( new Entry( 0, asset.Start, asset.End ) );
				if ( f is null ) continue;

				Asset Texture( uint field )
				{
					if ( s.List( f.Find( field ) ) is not { } pair ) return null;
					var chunk = s.Str( pair.Find( 20 ) );
					if ( chunk.Length > 0 ) return library.Find( Library.Qualify( chunk, asset.Chunk ), asset, AssetKind.Texture );
					// Cliff textures carry a file name only.
					var name = System.IO.Path.GetFileNameWithoutExtension( s.Str( pair.Find( 21 ) ) );
					if ( name.Length == 0 ) return null;
					foreach ( var a in pack.Assets )
						if ( a.Kind == AssetKind.Texture && System.IO.Path.GetFileNameWithoutExtension( a.Name ).Equals( name, StringComparison.OrdinalIgnoreCase ) ) return a;
					return null;
				}

				var set = new GroundSet { Atlas = Texture( 40 ), AtlasNormal = Texture( 41 ) };
				for ( uint i = 0; i < 4; i++ )
				{
					set.Side[i] = Texture( 42 + i * 3 );
					set.SideNormal[i] = Texture( 43 + i * 3 );
				}
				return set.Atlas is null ? null : set;
			}
		}
		return null;
	}

	/// <summary>One tile of the atlas as a picture of its own, so it can repeat.</summary>
	public static TextureData Tile( TextureData atlas, int tile )
	{
		int w = atlas.Width / 4, h = atlas.Height / 4;
		var rgba = new byte[w * h * 4];
		for ( int y = 0; y < h; y++ )
			Array.Copy( atlas.Rgba, ((tile / 4 * h + y) * atlas.Width + tile % 4 * w) * 4, rgba, y * w * 4, w * 4 );
		return new( w, h, rgba );
	}

	/// <summary>A square picture of the given size, averaged down or repeated up.</summary>
	public static TextureData Resize( TextureData from, int size )
	{
		var rgba = new byte[size * size * 4];
		int step = Math.Max( from.Width / size, 1 );
		for ( int y = 0; y < size; y++ )
			for ( int x = 0; x < size; x++ )
			{
				int sx = x * from.Width / size, sy = y * from.Height / size, r = 0, g = 0, b = 0, n = 0;
				for ( int j = 0; j < step && sy + j < from.Height; j++ )
					for ( int i = 0; i < step && sx + i < from.Width; i++, n++ )
					{
						int at = ((sy + j) * from.Width + sx + i) * 4;
						r += from.Rgba[at]; g += from.Rgba[at + 1]; b += from.Rgba[at + 2];
					}
				int to = (y * size + x) * 4;
				rgba[to] = (byte)(r / n); rgba[to + 1] = (byte)(g / n); rgba[to + 2] = (byte)(b / n); rgba[to + 3] = 255;
			}
		return new( size, size, rgba );
	}

	/// <summary>Blended cells: pixels per cell, the border repeated round each, and the page they are kept on.</summary>
	public const int CellPixels = 64, Gutter = 4, Slot = CellPixels + Gutter * 2, Page = 2048, PerRow = Page / Slot;

	/// <summary>
	/// Draws one cell whose corners are painted differently: the four tiles mixed by nearness to each corner,
	/// as the game does. Tiles are four cells across, so the cell's place within that repeat matters.
	/// </summary>
	/// <param name="tiles">The tiles of the corners (x, z), (x+1, z), (x, z+1), (x+1, z+1), each 4 cells wide.</param>
	public static void Blend( TextureData[] tiles, int x, int z, byte[] page, int slot )
	{
		int left = slot % PerRow * Slot, top = slot / PerRow * Slot, size = CellPixels * 4;
		var w = new float[4];
		for ( int j = 0; j < Slot; j++ )
			for ( int i = 0; i < Slot; i++ )
			{
				float fx = Math.Clamp( (i - Gutter + 0.5f) / CellPixels, 0, 1 ), fz = Math.Clamp( (j - Gutter + 0.5f) / CellPixels, 0, 1 );
				w[0] = (1 - fx) * (1 - fz); w[1] = fx * (1 - fz); w[2] = (1 - fx) * fz; w[3] = fx * fz;
				int sx = ((x & 3) * CellPixels + i - Gutter + size) % size, sz = ((z & 3) * CellPixels + j - Gutter + size) % size;
				int from = (sz * size + sx) * 4, to = ((top + j) * Page + left + i) * 4;
				for ( int c = 0; c < 3; c++ )
				{
					float sum = 0;
					for ( int k = 0; k < 4; k++ ) sum += tiles[k].Rgba[from + c] * w[k];
					page[to + c] = (byte)(sum + 0.5f);
				}
				page[to + 3] = 255;
			}
	}

	/// <summary>
	/// What one terrain sample is painted with: 0 to 15 is an atlas tile; 16 to 19 is a cliff side, used by
	/// cells without the ground flag. A cell is four bytes: height, flags, tile, side weights.
	/// </summary>
	public static int Paint( byte[] cells, int index )
	{
		if ( (cells[index * 4 + 1] >> 4 & 2) != 0 ) return cells[index * 4 + 2] & 15;
		int weights = cells[index * 4 + 3], side = 0;
		for ( int i = 1; i < 4; i++ )
			if ( (weights >> i * 2 & 3) > (weights >> side * 2 & 3) ) side = i;
		return 16 + side;
	}
}
