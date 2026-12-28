using System.Linq.Expressions;
using Hyperbee.Expressions.Compiler.Tests.TestSupport;
using static System.Linq.Expressions.Expression;

namespace Hyperbee.Expressions.Compiler.Tests.Expressions;

/// <summary>
/// Trees that nest deeper than the stack of one thread can follow. A program that builds its trees,
/// such as a long sum or a filter with many terms, makes them easily.
/// </summary>
[TestClass]
public class DeepTreeTests
{
    private const int Depth = 10_000;

    public static int Next( int value ) => value + 1;

    private static Expression Nest( Expression start, Func<Expression, Expression> step, int depth = Depth )
    {
        var tree = start;

        for ( var i = 0; i < depth; i++ )
            tree = step( tree );

        return tree;
    }

    private static readonly Dictionary<string, Func<Expression>> Trees = new()
    {
        ["add"] = () => Nest( Constant( 0 ), tree => Add( tree, Constant( 1 ) ) ),
        ["add on the right"] = () => Nest( Constant( 0 ), tree => Add( Constant( 1 ), tree ) ),
        ["call"] = () => Nest( Constant( 0 ), tree => Call( typeof( DeepTreeTests ).GetMethod( nameof( Next ) )!, tree ) ),
        ["coalesce"] = () => Coalesce( Nest( Constant( null, typeof( int? ) ), tree => Coalesce( tree, Constant( null, typeof( int? ) ) ) ), Constant( Depth ) ),
        ["coalesce on the right"] = () => Coalesce( Nest( Constant( Depth, typeof( int? ) ), tree => Coalesce( Constant( null, typeof( int? ) ), tree ) ), Constant( 3 ) ),
        ["conditional"] = () => Nest( Constant( Depth ), tree => Condition( Equal( Constant( 1 ), Constant( 2 ) ), Constant( 1 ), tree ) ),
        ["convert"] = () => Add( Nest( Constant( 0 ), tree => Convert( Convert( tree, typeof( long ) ), typeof( int ) ) ), Constant( Depth ) ),
        ["block"] = () => Add( Nest( Constant( 0 ), tree => Block( Empty(), tree ) ), Constant( Depth ) ),
        ["label"] = () =>
        {
            var end = Label( typeof( int ) );
            return Block( Nest( Empty(), tree => Block( tree, Empty() ) ), Return( end, Constant( Depth ) ), Label( end, Constant( 0 ) ) );
        },
        ["object constant"] = () => Block( Constant( new object() ), Nest( Constant( 0 ), tree => Add( tree, Constant( 1 ) ) ) ),
        ["object constant at the bottom"] = () => Nest( Block( Constant( new object() ), Constant( 0 ) ), tree => Add( tree, Constant( 1 ) ) ),
        ["closure"] = () =>
        {
            var x = Variable( typeof( int ), "x" );
            var read = Lambda<Func<int>>( Nest( x, tree => Add( tree, Constant( 1 ) ) ) );
            return Block( [x], Assign( x, Constant( 0 ) ), Invoke( Condition( Constant( true ), read, read ) ) );
        }
    };

    // The compiler doesn't check the stack at each expression, so how many of them a level has, before
    // and after the next level, must not matter

    public static IEnumerable<object[]> Widths() =>
        from before in Enumerable.Range( 0, 16 )
        from after in new[] { 0, 1 }
        select new object[] { before, after };

    [TestMethod]
    [DynamicData( nameof( Widths ) )]
    public void Compile_ShouldFollowADeepTree_OfAnyWidth( int before, int after )
    {
        Expression[] Leaves( int count ) => [.. Enumerable.Repeat( Constant( 1 ), count )];

        var tree = Nest( Constant( 7 ), inner => Block( typeof( int ), [.. Leaves( before ), after == 0 ? inner : Add( inner, Constant( 0 ) ), .. Leaves( after )] ), depth: 2000 );

        Assert.AreEqual( after == 0 ? 7 : 1, Lambda<Func<int>>( tree ).Compile( CompilerType.Hyperbee )() );
    }

    public static IEnumerable<object[]> Data() =>
        from name in Trees.Keys
        from compiler in new[] { CompilerType.System, CompilerType.Hyperbee }
        where compiler != CompilerType.System || name != "label" // .NET's compiler overflows the stack
        select new object[] { name, compiler };

    [TestMethod]
    [DynamicData( nameof( Data ) )]
    public void Compile_ShouldFollowADeepTree( string name, CompilerType compilerType )
    {
        var compiled = Lambda<Func<int>>( Trees[name]() ).Compile( compilerType );

        Assert.AreEqual( Depth, compiled() );
    }
}
