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

    private static Expression Nest( Expression start, Func<Expression, Expression> step )
    {
        var tree = start;

        for ( var i = 0; i < Depth; i++ )
            tree = step( tree );

        return tree;
    }

    private static readonly Dictionary<string, Func<Expression>> Trees = new()
    {
        ["add"] = () => Nest( Constant( 0 ), tree => Add( tree, Constant( 1 ) ) ),
        ["add on the right"] = () => Nest( Constant( 0 ), tree => Add( Constant( 1 ), tree ) ),
        ["call"] = () => Nest( Constant( 0 ), tree => Call( typeof( DeepTreeTests ).GetMethod( nameof( Next ) )!, tree ) ),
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
