using System.Linq.Expressions;
using System.Reflection;
using System.Reflection.Emit;
using Hyperbee.Expressions.Compiler.Tests.TestSupport;
using static System.Linq.Expressions.Expression;

namespace Hyperbee.Expressions.Compiler.Tests.Expressions;

/// <summary>
/// A lambda that captures variables is bound to them when it runs. These are the ways in which its
/// variables, its constants and its signature can get mixed up. The last compiler writes to a method.
/// </summary>
[TestClass]
public class ClosureBindingTests
{
    public delegate int RefFunc( ref int value );
    public delegate void OutAction( int value, out int result );

    private static readonly ParameterExpression X = Parameter( typeof( int ), "x" );
    private static readonly ParameterExpression Y = Parameter( typeof( int ), "y" );
    private static readonly ParameterExpression Z = Parameter( typeof( int ), "z" );

    public static IEnumerable<object[]> Compilers =>
        [["System"], ["Interpret"], ["Hyperbee"], ["Method"]];

    [TestMethod]
    [DynamicData( nameof( Compilers ) )]
    public void TwoClosures_ShouldShareAVariable( string compiler )
    {
        // Each writes, and the body writes after both are made
        var add = Variable( typeof( Func<int, int> ), "add" );
        var read = Variable( typeof( Func<int> ), "read" );

        var result = Run<Func<int, int>>( compiler, Lambda<Func<int, int>>(
            Block( [add, read],
                Assign( add, Lambda<Func<int, int>>( AddAssign( X, Y ), Y ) ),
                Assign( read, Lambda<Func<int>>( Multiply( X, Constant( 10 ) ) ) ),
                Invoke( add, Constant( 5 ) ),
                AddAssign( X, Constant( 100 ) ),
                Add( Invoke( read ), Invoke( add, Constant( 1 ) ) ) ),
            X ) )( 1 );

        Assert.AreEqual( 1060 + 107, result );
    }

    [TestMethod]
    [DynamicData( nameof( Compilers ) )]
    public void EachCall_ShouldHaveVariablesOfItsOwn( string compiler )
    {
        var counter = Run<Func<int, Func<int>>>( compiler, Lambda<Func<int, Func<int>>>( Lambda<Func<int>>( PreIncrementAssign( X ) ), X ) );

        var (first, second) = (counter( 0 ), counter( 100 ));

        Assert.AreEqual( 1, first() );
        Assert.AreEqual( 101, second() );
        Assert.AreEqual( 2, first() );
        Assert.AreEqual( 102, second() );
    }

    [TestMethod]
    [DynamicData( nameof( Compilers ) )]
    public void EachPassOfALoop_ShouldHaveAVariableOfItsOwn( string compiler )
    {
        var list = Variable( typeof( List<Func<int>> ), "list" );
        var done = Label();

        var functions = Run<Func<List<Func<int>>>>( compiler, Lambda<Func<List<Func<int>>>>(
            Block( [list, X],
                Assign( list, New( typeof( List<Func<int>> ) ) ),
                Loop( Block( [Y],
                    IfThen( Equal( X, Constant( 3 ) ), Break( done ) ),
                    Assign( Y, PostIncrementAssign( X ) ),
                    Call( list, "Add", null, Lambda<Func<int>>( Add( PostIncrementAssign( Y ), Multiply( X, Constant( 100 ) ) ) ) ) ), done ),
                list ) ) )();

        CollectionAssert.AreEqual( new[] { 300, 301, 302 }, functions.Select( f => f() ).ToArray() );
        CollectionAssert.AreEqual( new[] { 301, 302, 303 }, functions.Select( f => f() ).ToArray() );
    }

    [TestMethod]
    [DynamicData( nameof( Compilers ) )]
    public void NestedClosures_ShouldWriteEveryLevel( string compiler )
    {
        var deepest = Lambda<Func<int, int>>( Block( AddAssign( X, Z ), AddAssign( Y, X ), Add( Multiply( X, Constant( 1000 ) ), Y ) ), Z );
        var middle = Lambda<Func<int, Func<int, int>>>( Block( PreIncrementAssign( X ), deepest ), Y );
        var outer = Run<Func<int, Func<int, Func<int, int>>>>( compiler, Lambda<Func<int, Func<int, Func<int, int>>>>( middle, X ) );

        var second = outer( 1 );
        var (left, right) = (second( 10 ), second( 20 ));

        Assert.AreEqual( 3 * 1000 + 3 + 1000 + 10 + 1, left( 1 ) );
        Assert.AreEqual( 5 * 1000 + 25, right( 1 ) );
        Assert.AreEqual( 6 * 1000 + 20, left( 1 ) );
    }

    [TestMethod]
    [DynamicData( nameof( Compilers ) )]
    public void OneLambdaInTwoPlaces_ShouldBindToTheSameVariable( string compiler )
    {
        var add = Lambda<Func<int, int>>( AddAssign( X, Y ), Y );
        var first = Variable( typeof( Func<int, int> ), "first" );

        var result = Run<Func<int, int>>( compiler, Lambda<Func<int, int>>(
            Block( [first],
                Assign( first, add ),
                Invoke( first, Constant( 1 ) ),
                Invoke( add, Constant( 10 ) ),
                Call( typeof( ClosureBindingTests ), nameof( CallTwice ), null, add ) ),
            X ) )( 1000 );

        Assert.AreEqual( 1211, result );
    }

    [TestMethod]
    [DynamicData( nameof( Compilers ) )]
    public void RefParameter_ShouldBeWritten( string compiler )
    {
        var value = Parameter( typeof( int ).MakeByRefType(), "value" );

        var function = Run<Func<int, RefFunc>>( compiler, Lambda<Func<int, RefFunc>>(
            Lambda<RefFunc>( Block( AddAssign( value, X ), PreIncrementAssign( X ) ), value ), X ) )( 5 );

        var number = 100;

        Assert.AreEqual( 6, function( ref number ) );
        Assert.AreEqual( 105, number );
        Assert.AreEqual( 7, function( ref number ) );
        Assert.AreEqual( 111, number );
    }

    [TestMethod]
    [DynamicData( nameof( Compilers ) )]
    public void OutParameter_ShouldBeWritten( string compiler )
    {
        var output = Parameter( typeof( int ).MakeByRefType(), "output" );

        var action = Run<Func<int, OutAction>>( compiler, Lambda<Func<int, OutAction>>(
            Lambda<OutAction>( Assign( output, Add( X, Y ) ), Y, output ), X ) )( 5 );

        action( 2, out var number );
        Assert.AreEqual( 7, number );
    }

    [TestMethod]
    [DynamicData( nameof( Compilers ) )]
    public void RefParameter_ShouldBeWritten_WhenInvokedInPlace( string compiler )
    {
        var value = Parameter( typeof( int ).MakeByRefType(), "value" );
        var number = Variable( typeof( int ), "number" );

        var result = Run<Func<int, int>>( compiler, Lambda<Func<int, int>>(
            Block( [number],
                Assign( number, Constant( 100 ) ),
                Invoke( Lambda<RefFunc>( Block( AddAssign( value, X ), PreIncrementAssign( X ) ), value ), number ),
                Add( Multiply( number, Constant( 1000 ) ), X ) ),
            X ) )( 5 );

        Assert.AreEqual( 105006, result );
    }

    // Func and Action have room for 16 parameters, so the counts around it matter

    public static IEnumerable<object[]> Counts() =>
        from count in new[] { 1, 14, 15, 16, 17, 18, 40 }
        from compiler in Compilers
        select new object[] { count, compiler[0] };

    [TestMethod]
    [DynamicData( nameof( Counts ) )]
    public void ManyVariables_ShouldBeCaptured( int count, string compiler )
    {
        var variables = Enumerable.Range( 0, count ).Select( i => Variable( typeof( int ), $"v{i}" ) ).ToArray();
        var sum = variables.Aggregate<ParameterExpression, Expression>( X, ( left, right ) => Add( Multiply( left, Constant( 3 ) ), PostIncrementAssign( right ) ) );
        var expected = Enumerable.Range( 0, count ).Aggregate( 1, ( left, right ) => left * 3 + right );
        var values = variables.Select( ( v, i ) => (Expression) Assign( v, Constant( i ) ) );

        // Once as a value, once invoked in place, and once without a result

        var made = Run<Func<Func<int, int>>>( compiler, Lambda<Func<Func<int, int>>>(
            Block( variables, [.. values, Lambda<Func<int, int>>( sum, X )] ) ) );

        var invoked = Run<Func<int>>( compiler, Lambda<Func<int>>(
            Block( variables, [.. values, Invoke( Lambda<Func<int, int>>( sum, X ), Constant( 1 ) )] ) ) );

        var action = Variable( typeof( Action<int> ), "action" );
        var last = variables[^1];

        var changed = Run<Func<int>>( compiler, Lambda<Func<int>>(
            Block( [.. variables, action], [.. values, Assign( action, Lambda<Action<int>>( Assign( last, sum ), X ) ), Invoke( action, Constant( 1 ) ), last] ) ) );

        Assert.AreEqual( expected, made()( 1 ) );
        Assert.AreEqual( expected, invoked() );
        Assert.AreEqual( expected, changed() );
    }

    [TestMethod]
    [DynamicData( nameof( Counts ) )]
    public void ManyVariables_ShouldBeCaptured_ThroughTwoLambdas( int count, string compiler )
    {
        var variables = Enumerable.Range( 0, count ).Select( i => Variable( typeof( int ), $"v{i}" ) ).ToArray();
        var sum = variables.Aggregate<ParameterExpression, Expression>( X, Add );

        var function = Run<Func<Func<Func<int, int>>>>( compiler, Lambda<Func<Func<Func<int, int>>>>(
            Block( variables, [
                .. variables.Select( ( v, i ) => Assign( v, Constant( i ) ) ),
                Lambda<Func<Func<int, int>>>( Block( PreIncrementAssign( variables[0] ), Lambda<Func<int, int>>( sum, X ) ) )] ) ) )();

        function();

        Assert.AreEqual( 100 + 2 + count * ( count - 1 ) / 2, function()( 100 ) );
    }

    [TestMethod]
    [DataRow( CompilerType.System )]
    [DataRow( CompilerType.Interpret )]
    [DataRow( CompilerType.Hyperbee )]
    public void Constants_ShouldNotMixWithVariables( CompilerType compilerType )
    {
        // Objects can't be written to a method, so this has only the other compilers
        var (first, second) = (new List<int> { 1 }, new List<int> { 2, 2 });
        var text = Variable( typeof( string ), "text" );

        static Expression Count( List<int> list ) => Property( Constant( list ), "Count" );

        var function = Lambda<Func<int, Func<int, Func<string>>>>(
            Block( [text],
                Assign( text, Call( Property( Constant( second ), "Count" ), "ToString", null ) ),
                Lambda<Func<int, Func<string>>>(
                    Block(
                        AddAssign( X, Count( first ) ),
                        Lambda<Func<string>>( Call( typeof( string ).GetMethod( "Concat", [typeof( string ), typeof( string )] )!, text, Call( Add( Add( X, Y ), Count( second ) ), "ToString", null ) ) ) ),
                    Y ) ),
            X ).Compile( compilerType );

        var made = function( 10 );

        Assert.AreEqual( "2113", made( 100 )() );
        Assert.AreEqual( "2214", made( 200 )() );
        Assert.AreEqual( "2113", function( 10 )( 100 )() );
    }

    [TestMethod]
    [DataRow( CompilerType.System )]
    [DataRow( CompilerType.Hyperbee )]
    public void QuotedLambda_ShouldShareTheVariableOfAClosure( CompilerType compilerType )
    {
        var write = Variable( typeof( Action<int> ), "write" );

        var tree = Lambda<Func<int, Expression<Func<int>>>>(
            Block( [write],
                Assign( write, Lambda<Action<int>>( Assign( X, Y ), Y ) ),
                Invoke( write, Constant( 7 ) ),
                Invoke( Lambda<Func<Expression<Func<int>>>>( Quote( Lambda<Func<int>>( PreIncrementAssign( X ) ) ) ) ) ),
            X );

        var quoted = tree.Compile( compilerType )( 1 ).Compile();

        Assert.AreEqual( 8, quoted() );
        Assert.AreEqual( 9, quoted() );
    }

    [TestMethod]
    [DynamicData( nameof( Compilers ) )]
    public void Closure_ShouldCallItself( string compiler )
    {
        var self = Variable( typeof( Func<int, int> ), "self" );

        var factorial = Run<Func<Func<int, int>>>( compiler, Lambda<Func<Func<int, int>>>(
            Block( [self], Assign( self, Lambda<Func<int, int>>(
                Condition( LessThan( X, Constant( 2 ) ), Constant( 1 ), Multiply( X, Invoke( self, Subtract( X, Constant( 1 ) ) ) ) ), X ) ), self ) ) )();

        Assert.AreEqual( 120, factorial( 5 ) );
    }

    [TestMethod]
    [DynamicData( nameof( Compilers ) )]
    public void Closure_ShouldRunInATryAndInsideAnExpression( string compiler )
    {
        // Values wait on the stack while the closure is made
        var function = Run<Func<int, int>>( compiler, Lambda<Func<int, int>>(
            Add( X, TryCatchFinally(
                Call( typeof( ClosureBindingTests ), nameof( CallTwice ), null, Lambda<Func<int, int>>( Condition( GreaterThan( AddAssign( X, Y ), Constant( 50 ) ), Throw( New( typeof( InvalidOperationException ) ), typeof( int ) ), X ), Y ) ),
                AddAssign( X, Constant( 1 ) ),
                Catch( typeof( InvalidOperationException ), Negate( X ) ) ) ),
            X ) );

        Assert.AreEqual( 1 - 101, function( 1 ) );       // the first call throws
        Assert.AreEqual( -400 - 200, function( -400 ) ); // both calls add 100
    }

    public static int CallTwice( Func<int, int> function )
    {
        function( 100 );
        return function( 100 );
    }

    private static T Run<T>( string compiler, Expression<T> lambda ) where T : Delegate
    {
        if ( compiler != "Method" )
            return lambda.Compile( Enum.Parse<CompilerType>( compiler ) );

        var type = AssemblyBuilder.DefineDynamicAssembly( new AssemblyName( "Closures" ), AssemblyBuilderAccess.RunAndCollect )
            .DefineDynamicModule( "Closures" )
            .DefineType( "Closures", TypeAttributes.Public );

        var method = type.DefineMethod( "Run", MethodAttributes.Public | MethodAttributes.Static, lambda.ReturnType,
            [.. lambda.Parameters.Select( p => p.Type )] );

        HyperbeeCompiler.CompileToMethod( lambda, method );

        return type.CreateType().GetMethod( "Run" )!.CreateDelegate<T>();
    }
}
