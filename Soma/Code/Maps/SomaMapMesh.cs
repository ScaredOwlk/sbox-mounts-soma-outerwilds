using NQuat = System.Numerics.Quaternion;
using NVec2 = System.Numerics.Vector2;
using NVec3 = System.Numerics.Vector3;

namespace Soma.Maps;

/// <summary>Triangles for a primitive or decal, already in s&amp;box space.</summary>
sealed class SomaMapMesh
{
	public readonly List<NVec3> Positions = [];
	public readonly List<NVec3> Normals = [];
	public readonly List<NVec3> Tangents = [];
	public readonly List<float> Handedness = [];
	public readonly List<NVec2> Uvs = [];
	public readonly List<int> Indices = [];

	void Add( NVec3 position, NVec3 normal, NVec3 tangent, float handedness, NVec2 uv )
	{
		Positions.Add( position );
		Normals.Add( normal );
		Tangents.Add( tangent );
		Handedness.Add( handedness );
		Uvs.Add( uv );
	}

	/// <summary>Add a triangle, wound counter clockwise as seen from the side its normals face.</summary>
	void Triangle( int a, int b, int c )
	{
		var face = NVec3.Cross( Positions[b] - Positions[a], Positions[c] - Positions[a] );
		if ( NVec3.Dot( face, Normals[a] + Normals[b] + Normals[c] ) < 0f ) (b, c) = (c, b);
		Indices.Add( a );
		Indices.Add( b );
		Indices.Add( c );
	}

	/// <summary>Vertex and triangle access for generators that build their own grids (terrain).</summary>
	public int AddVertex( NVec3 position, NVec3 normal, NVec3 tangent, NVec2 uv )
	{
		Add( position, normal, tangent, 1f, uv );
		return Positions.Count - 1;
	}

	public void AddTriangle( int a, int b, int c ) => Triangle( a, b, c );

	/// <summary>A flat rectangle in the local XZ plane facing +Y, with its four corner UVs stored in the map.</summary>
	public void AddPlane( SomaMapObject plane )
	{
		var from = plane.Vec3( "StartCorner" );
		var to = plane.Vec3( "EndCorner" );
		var rotation = SomaSpace.HplRotation( plane.Rotation );
		var scale = plane.Scale;
		var origin = plane.Position;

		// Corner1 = (start x, end z), Corner2 = start, Corner3 = (end x, start z), Corner4 = end.
		NVec3[] corners = [new( from.X, from.Y, to.Z ), from, new( to.X, from.Y, from.Z ), to];

		var normal = SomaSpace.Direction( NVec3.Transform( NVec3.UnitY, rotation ) );
		var tangent = SomaSpace.Direction( NVec3.Transform( NVec3.UnitX, rotation ) );
		var first = Positions.Count;

		for ( var i = 0; i < 4; i++ )
		{
			var uv = plane.Floats( $"Corner{i + 1}UV" );
			var position = origin + NVec3.Transform( corners[i] * scale, rotation );
			Add( SomaSpace.Position( position ), normal, tangent, 1f, uv.Length >= 2 ? new NVec2( uv[0], uv[1] ) : default );
		}

		Triangle( first, first + 1, first + 2 );
		Triangle( first + 2, first + 3, first );
	}

	/// <summary>The editor already clipped each decal to the surfaces it lands on and stored the result in world space.</summary>
	public void AddDecal( SomaMapObject decal )
	{
		var mesh = decal.Element.Elements().FirstOrDefault( e => e.Name == "DecalMesh" );
		if ( mesh == null ) return;

		float[] Array( string name ) =>
			SomaMap.ParseFloats( mesh.Elements().FirstOrDefault( e => e.Name == name )?.Attribute( "Array" )?.Value );

		var positions = Array( "Positions" ); // x y z w
		var normals = Array( "Normals" );     // x y z
		var tangents = Array( "Tangents" );   // x y z handedness
		var uvs = Array( "TexCoords" );       // u v w
		var indices = Array( "Indices" );
		var count = positions.Length / 4;
		if ( normals.Length < count * 3 || tangents.Length < count * 4 || uvs.Length < count * 3 ) return;

		var first = Positions.Count;
		for ( var i = 0; i < count; i++ )
		{
			var normal = SomaSpace.Direction( new( normals[i * 3], normals[i * 3 + 1], normals[i * 3 + 2] ) );
			var position = SomaSpace.Position( new( positions[i * 4], positions[i * 4 + 1], positions[i * 4 + 2] ) );
			var tangent = SomaSpace.Direction( new( tangents[i * 4], tangents[i * 4 + 1], tangents[i * 4 + 2] ) );

			// Lift very slightly so decals don't flicker against the surface under them.
			Add( position + normal * 0.05f, normal, tangent, tangents[i * 4 + 3], new( uvs[i * 3], uvs[i * 3 + 1] ) );
		}

		for ( var i = 0; i + 2 < indices.Length; i += 3 )
		{
			int a = (int)indices[i], b = (int)indices[i + 1], c = (int)indices[i + 2];
			if ( a >= 0 && b >= 0 && c >= 0 && a < count && b < count && c < count )
				Triangle( first + a, first + b, first + c );
		}
	}
}
