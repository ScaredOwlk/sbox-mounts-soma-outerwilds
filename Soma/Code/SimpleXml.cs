using System;
using System.Net;
using System.Text;

namespace Soma;

/// <summary>An XML attribute. Names have any namespace prefix removed.</summary>
sealed class XAtt( string name, string value )
{
	public string Name { get; } = name;
	public string Value { get; } = value;
}

/// <summary>
/// A tiny XML element tree. s&amp;box's API whitelist blocks System.Xml, so SOMA's .ent, .mat and Collada
/// files are read with this instead. Names have any namespace prefix removed.
/// </summary>
sealed class XEl
{
	public string Name { get; }
	public string Value { get; private set; } = "";
	public XEl Parent { get; private set; }
	readonly List<XEl> children = [];
	readonly List<XAtt> attributes = [];

	XEl( string name ) => Name = name;

	/// <summary>The document's root element.</summary>
	public XEl Root => children.FirstOrDefault();

	public IEnumerable<XEl> Elements() => children;
	public IEnumerable<XAtt> Attributes() => attributes;

	public XAtt Attribute( string name )
	{
		foreach ( var a in attributes )
			if ( a.Name == name ) return a;
		return null;
	}

	/// <summary>All elements below this one, in document order.</summary>
	public IEnumerable<XEl> Descendants()
	{
		var stack = new Stack<XEl>();
		for ( int i = children.Count - 1; i >= 0; i-- ) stack.Push( children[i] );
		while ( stack.Count > 0 )
		{
			var e = stack.Pop();
			yield return e;
			for ( int i = e.children.Count - 1; i >= 0; i-- ) stack.Push( e.children[i] );
		}
	}

	public static XEl Parse( Stream stream )
	{
		// Decoded by hand: StreamReader was a compiler-rewritten wrapper before API 39, and mounts built then fail to load.
		using var copy = new MemoryStream();
		stream.CopyTo( copy );
		return Parse( Encoding.UTF8.GetString( copy.ToArray() ).TrimStart( '\uFEFF' ) );
	}

	public static XEl Parse( string text )
	{
		if ( text is null ) throw new InvalidDataException( "Missing XML data." );

		var root = new XEl( "" );
		var stack = new Stack<XEl>();
		stack.Push( root );
		var sb = new StringBuilder();
		int i = 0;

		static string Local( string name )
		{
			var colon = name.IndexOf( ':' );
			return colon >= 0 ? name[(colon + 1)..] : name;
		}

		void Space() { while ( i < text.Length && char.IsWhiteSpace( text[i] ) ) i++; }

		string Token()
		{
			int start = i;
			while ( i < text.Length && !char.IsWhiteSpace( text[i] ) && text[i] is not ('/' or '>' or '=' or '?') ) i++;
			if ( start == i ) throw new InvalidDataException( $"Bad XML name at {i}" );
			return text[start..i];
		}

		int Find( string token )
		{
			int end = text.IndexOf( token, i, StringComparison.Ordinal );
			if ( end < 0 ) throw new InvalidDataException( $"Missing XML terminator {token}" );
			return end;
		}

		bool At( string token ) => string.CompareOrdinal( text, i, token, 0, token.Length ) == 0;

		while ( i < text.Length )
		{
			if ( text[i] != '<' )
			{
				int end = text.IndexOf( '<', i );
				if ( end < 0 ) end = text.Length;
				var chunk = text.AsSpan( i, end - i ).Trim();
				if ( !chunk.IsEmpty )
				{
					var current = stack.Peek();
					current.Value += chunk.IndexOf( '&' ) >= 0 ? WebUtility.HtmlDecode( chunk.ToString() ) : chunk.ToString();
				}
				i = end;
				continue;
			}

			if ( At( "<!--" ) ) { i = Find( "-->" ) + 3; continue; }
			if ( At( "<?" ) ) { i = Find( "?>" ) + 2; continue; }
			if ( At( "<![CDATA[" ) )
			{
				i += 9;
				int end = Find( "]]>" );
				stack.Peek().Value += text[i..end];
				i = end + 3;
				continue;
			}
			if ( At( "<!" ) ) { i = Find( ">" ) + 1; continue; } // DOCTYPE

			i++;
			if ( i < text.Length && text[i] == '/' )
			{
				i++;
				var closing = Local( Token() );
				Space();
				if ( stack.Count <= 1 || stack.Pop().Name != closing || i >= text.Length || text[i++] != '>' )
					throw new InvalidDataException( $"Invalid closing tag {closing}" );
				continue;
			}

			var node = new XEl( Local( Token() ) ) { Parent = stack.Peek() };
			stack.Peek().children.Add( node );

			for ( ; ; )
			{
				Space();
				if ( i >= text.Length ) throw new InvalidDataException( "Unterminated XML element" );
				if ( text[i] == '>' ) { i++; stack.Push( node ); break; }
				if ( At( "/>" ) ) { i += 2; break; }

				var key = Local( Token() );
				Space();
				if ( i >= text.Length || text[i++] != '=' ) throw new InvalidDataException( $"Missing = after {key}" );
				Space();
				if ( i >= text.Length ) throw new InvalidDataException( $"Missing value for {key}" );

				string value;
				if ( text[i] is '"' or '\'' )
				{
					var quote = text[i++];
					int end = text.IndexOf( quote, i );
					if ( end < 0 ) throw new InvalidDataException( $"Unterminated attribute {key}" );
					value = text[i..end];
					i = end + 1;
				}
				else
				{
					int start = i;
					while ( i < text.Length && !char.IsWhiteSpace( text[i] ) && text[i] is not ('/' or '>') ) i++;
					value = text[start..i];
				}

				node.attributes.Add( new XAtt( key, value.IndexOf( '&' ) >= 0 ? WebUtility.HtmlDecode( value ) : value ) );
			}
		}

		if ( stack.Count != 1 ) throw new InvalidDataException( "Incomplete XML" );
		return root;
	}
}
