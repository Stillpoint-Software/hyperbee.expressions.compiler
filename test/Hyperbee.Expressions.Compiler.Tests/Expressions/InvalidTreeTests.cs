using System.Linq.Expressions;
using System.Reflection;
using Hyperbee.Expressions.Compiler.Tests.TestSupport;
using static System.Linq.Expressions.Expression;

namespace Hyperbee.Expressions.Compiler.Tests.Expressions;

/// <summary>
/// Trees that can be built but mean nothing, such as a jump into a try. The compiler has to say so,
/// as .NET's do, and not give a wrong answer or a program that the runtime refuses.
/// </summary>
[TestClass]
public class InvalidTreeTests
{
    public abstract class Shape
    {
        protected Shape() { }
    }

    private static readonly Dictionary<string, Func<Expression>> Trees = new()
    {
        ["a jump to no label"] = () => Block( Goto( Label( "end" ) ), Constant( 1 ) ),
        ["a jump with a value to no label"] = () => Return( Label( typeof( int ), "end" ), Constant( 1 ), typeof( int ) ),
        ["a jump out of a finally"] = () => With( end => Block( TryFinally( Empty(), Goto( end ) ), Label( end ) ) ),
        ["a jump out of a filter"] = () => With( end => Block(
            TryCatch( Empty(), Catch( typeof( Exception ), Empty(), Block( Goto( end ), Constant( true ) ) ) ), Label( end ) ) ),
        ["a jump into a try"] = () => With( end => Block( Goto( end ), TryFinally( Label( end ), Empty() ) ) ),
        ["a jump into a catch"] = () => With( end => Block( Goto( end ), TryCatch( Empty(), Catch( typeof( Exception ), Label( end ) ) ) ) ),
        ["a jump into an expression"] = () => With( end => Block( Goto( end ), Add( Block( Label( end ), Constant( 1 ) ), Constant( 2 ) ) ) ),
        ["a jump with a value into a block"] = () => With( typeof( int ), end => Block( Break( end, Constant( 1 ) ), Block( Label( end, Constant( 0 ) ) ) ) ),
        ["a jump to one of two labels"] = () => With( end => Block( Goto( end ), Block( Label( end ) ), Block( Label( end ) ) ) ),
        ["a jump back to one of two labels"] = () => With( end => Block( Block( Label( end ) ), Block( Label( end ) ), Goto( end ) ) ),
        ["a label twice in a block"] = () => With( end => Block( Goto( end ), Label( end ), Label( end ) ) ),
        ["a label inside its own scope"] = () => With( end => Block( Label( end ), Block( Label( end ) ) ) ),
        ["a loop with one label for both"] = () => With( end => Loop( Break( end ), end, end ) ),
        ["a loop with the label of the loop around it"] = () => With( end => Loop( Loop( Break( end ), end ), end ) ),
        ["a break outside its loop"] = () => With( end => Block( Break( end ), Loop( Break( end ), end ), Loop( Break( end ), end ) ) ),
        ["a jump out of an invoked lambda"] = () => With( end => Block( Invoke( Lambda( Goto( end ) ) ), Label( end ) ) ),
        ["a jump out of a nested lambda"] = () => With( end => Block( Lambda<Action>( Goto( end ) ), Label( end ) ) ),
        ["a variable that nothing declares"] = () => Parameter( typeof( int ), "lost" ),
        ["a variable that nothing declares, assigned"] = () => Assign( Parameter( typeof( int ), "lost" ), Constant( 1 ) ),
        ["a variable outside its block"] = () => WithVariable( x => Block( Block( [x], Assign( x, Constant( 1 ) ) ), x ) ),
        ["a caught exception outside its handler"] = () =>
        {
            var ex = Parameter( typeof( Exception ), "ex" );
            return Block( TryCatch( Empty(), Catch( ex, Empty() ) ), ex );
        },
        ["a variable that nothing declares, in a filter"] = () =>
            TryCatch( Empty(), Catch( typeof( Exception ), Empty(), Parameter( typeof( bool ), "lost" ) ) ),
        ["a variable that nothing declares, in a lambda"] = () => Lambda<Func<int>>( Parameter( typeof( int ), "lost" ) ),
        ["a try in a filter"] = () => TryCatch( Empty(), Catch( typeof( Exception ), Empty(), TryFinally( Constant( true ), Empty() ) ) ),
        ["a try that catches, in a filter"] = () =>
            TryCatch( Empty(), Catch( typeof( Exception ), Empty(), TryCatch( Constant( true ), Catch( typeof( Exception ), Constant( false ) ) ) ) ),
        ["a new abstract class"] = () => New( typeof( Shape ).GetConstructors( BindingFlags.Instance | BindingFlags.NonPublic )[0] )
    };

    private static Expression With( Func<LabelTarget, Expression> tree ) => tree( Label( "end" ) );
    private static Expression With( Type type, Func<LabelTarget, Expression> tree ) => tree( Label( type, "end" ) );
    private static Expression WithVariable( Func<ParameterExpression, Expression> tree ) => tree( Variable( typeof( int ), "x" ) );

    public static IEnumerable<object[]> Data() =>
        from name in Trees.Keys
        from compiler in new[] { CompilerType.System, CompilerType.Hyperbee }
        select new object[] { name, compiler };

    [TestMethod]
    [DynamicData( nameof( Data ) )]
    public void Compile_ShouldRefuse( string name, CompilerType compilerType )
    {
        var tree = Trees[name]();

        Assert.ThrowsExactly<InvalidOperationException>( () => Lambda<Action>( Block( typeof( void ), tree ) ).Compile( compilerType ) );

        // An object that needs the constants array makes other passes run first

        Assert.ThrowsExactly<InvalidOperationException>( () =>
            Lambda<Action>( Block( typeof( void ), Constant( new object() ), tree ) ).Compile( compilerType ) );
    }
}
