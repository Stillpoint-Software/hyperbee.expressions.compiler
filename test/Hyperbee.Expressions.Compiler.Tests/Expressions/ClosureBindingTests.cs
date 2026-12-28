using System.Linq.Expressions;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;
using System.Text;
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

    // The compiler makes the first closure of a lambda in another way than the ones after it

    private const int Many = 100;

    private static readonly ParameterExpression[] Numbers = [.. Enumerable.Range( 0, 6 ).Select( i => Parameter( typeof( int ), $"n{i}" ) )];

    [TestMethod]
    [DynamicData( nameof( Compilers ) )]
    public void ManyPairsOfClosures_ShouldEachShareTheirVariable( string compiler )
    {
        var pair = Run<Func<int, Func<int>[]>>( compiler, Lambda<Func<int, Func<int>[]>>(
            NewArrayInit( typeof( Func<int> ), Lambda<Func<int>>( PreIncrementAssign( X ) ), Lambda<Func<int>>( AddAssign( X, Constant( 10 ) ) ), Lambda<Func<int>>( X ) ),
            X ) );

        var pairs = Enumerable.Range( 0, Many ).Select( i => pair( i * 1000 ) ).ToArray();

        for ( var i = 0; i < Many; i++ )
        {
            Assert.AreEqual( i * 1000 + 1, pairs[i][0]() );
            Assert.AreEqual( i * 1000 + 11, pairs[i][1]() );
            Assert.AreEqual( i * 1000 + 12, pairs[i][0]() );
            Assert.AreEqual( i * 1000 + 12, pairs[i][2]() );
        }
    }

    public delegate int Custom( int value );

    public static IEnumerable<object[]> DelegateTypes() =>
        from type in new[]
        {
            typeof( Func<int> ), typeof( Func<int, int> ), typeof( Func<int, int, int> ), typeof( Func<int, int, int, int> ),
            typeof( Func<int, int, int, int, int> ), typeof( Func<int, int, int, int, int, int> ),
            typeof( Action ), typeof( Action<int> ), typeof( Action<int, int> ), typeof( Action<int, int, int> ),
            typeof( Action<int, int, int, int> ), typeof( Action<int, int, int, int, int> ), typeof( Custom )
        }
        from compiler in Compilers
        select new object[] { type, compiler[0] };

    [TestMethod]
    [DynamicData( nameof( DelegateTypes ) )]
    public void ManyClosures_ShouldBindEachDelegateType( Type type, string compiler )
    {
        // The variable gets each argument at its own digit, and a constant that is an object

        var list = Constant( new List<int> { 1, 2, 3 } );
        var parameters = Numbers[..type.GetMethod( "Invoke" )!.GetParameters().Length];
        var sum = parameters.Aggregate<ParameterExpression, Expression>( compiler == "Method" ? Constant( 3 ) : Property( list, "Count" ), ( left, right ) => Add( Multiply( left, Constant( 10 ) ), right ) );

        var make = Run<Func<int, Func<int>, Delegate[]>>( compiler, Lambda<Func<int, Func<int>, Delegate[]>>(
            NewArrayInit( typeof( Delegate ), Lambda( type, AddAssign( X, sum ), parameters ), Lambda<Func<int>>( X ) ),
            X, Parameter( typeof( Func<int> ) ) ) );

        var made = Enumerable.Range( 0, Many ).Select( i => make( i * 1_000_000, null! ) ).ToArray();
        var arguments = Enumerable.Range( 1, parameters.Length ).Select( n => (object) n ).ToArray();
        var expected = arguments.Aggregate( 3, ( left, right ) => left * 10 + (int) right );

        for ( var i = 0; i < Many; i++ )
        {
            Assert.AreEqual( type, made[i][0].GetType() );

            var result = made[i][0].DynamicInvoke( arguments );

            if ( result != null )
                Assert.AreEqual( i * 1_000_000 + expected, result );

            Assert.AreEqual( i * 1_000_000 + expected, ( (Func<int>) made[i][1] )() );
        }
    }

    [TestMethod]
    [DynamicData( nameof( DelegateTypes ) )]
    public void ManyClosures_ShouldHaveTheSameMethod( Type type, string compiler )
    {
        // Code that inspects a delegate must not see how many were made before it

        var parameters = Numbers[..type.GetMethod( "Invoke" )!.GetParameters().Length];
        var make = Run<Func<int, Delegate>>( compiler, Lambda<Func<int, Delegate>>( Lambda( type, PreIncrementAssign( X ), "Named", parameters ), X ) );
        var made = Enumerable.Range( 0, Many ).Select( make ).ToArray();

        foreach ( var closure in made )
        {
            Assert.AreEqual( made[0].Method, closure.Method );
            Assert.AreEqual( made[0].Target!.GetType(), closure.Target!.GetType() );
        }

        Assert.AreEqual( Many, made.Select( closure => closure.Target ).Distinct().Count() );
        Assert.AreEqual( Many, made.Distinct().Count() );

        if ( compiler == "Hyperbee" )
            Assert.AreEqual( "Named", made[^1].Method.Name );
    }

    [TestMethod]
    [DataRow( CompilerType.System )]
    [DataRow( CompilerType.Hyperbee )]
    public void Target_ShouldBeAClosure_WithTheConstants( CompilerType compilerType )
    {
        var list = new List<int> { 1, 2, 3 };

        var without = ClosureOf( Lambda<Func<int, int>>( Add( X, Constant( 1 ) ), X ).Compile( compilerType ) );
        var with = ClosureOf( Lambda<Func<int, int>>( Add( X, Property( Constant( list ), "Count" ) ), X ).Compile( compilerType ) );

        Assert.AreEqual( 0, without.Constants!.Length );
        Assert.IsNull( without.Locals );

        Assert.AreSame( list, with.Constants!.Single() );
        Assert.IsNull( with.Locals );
    }

    [TestMethod]
    [DataRow( CompilerType.System )]
    [DataRow( CompilerType.Hyperbee )]
    public void Target_ShouldBeAClosure_WithTheVariables( CompilerType compilerType )
    {
        // Each closure has variables of its own. Code can change them, and the closure sees that.

        var list = new List<int> { 1, 2, 3 };

        var make = Lambda<Func<int, Func<int>>>( Lambda<Func<int>>( AddAssign( X, Property( Constant( list ), "Count" ) ) ), X ).Compile( compilerType );
        var made = Enumerable.Range( 0, Many ).Select( make ).ToArray();
        var targets = made.Select( ClosureOf ).ToArray();

        for ( var i = 0; i < Many; i++ )
        {
            Assert.AreSame( list, targets[i].Constants!.Single() );
            Assert.AreSame( targets[0].Constants, targets[i].Constants );

            var variable = targets[i].Locals!.OfType<StrongBox<int>>().Single();

            Assert.AreEqual( i, variable.Value );
            Assert.AreEqual( i + 3, made[i]() );
            Assert.AreEqual( i + 3, variable.Value );

            variable.Value = 100;
            Assert.AreEqual( 103, made[i]() );
        }
    }

    [TestMethod]
    [DataRow( CompilerType.System )]
    [DataRow( CompilerType.Hyperbee )]
    public void Target_ShouldHaveNoConstants_WhenAClosureUsesNone( CompilerType compilerType )
    {
        var make = Lambda<Func<int, Func<int>>>( Lambda<Func<int>>( PreIncrementAssign( X ) ), X ).Compile( compilerType );
        var target = ClosureOf( make( 1 ) );

        Assert.IsNull( target.Constants );
        Assert.AreEqual( 1, target.Locals!.OfType<StrongBox<int>>().Single().Value );
    }

    public static IEnumerable<object[]> Values =>
    [
        [0m], [1m], [-1m], [49.95m], [-0.0m], [1.000m], [decimal.MaxValue], [decimal.MinValue], [0.0000000000000000000000000001m],
        [DayOfWeek.Friday], [(DayOfWeek) ( -1 )], [ByteEnum.Last], [LongEnum.Last], [LongEnum.First], [ULongEnum.Last], [SByteEnum.First], [UIntEnum.Last]
    ];

    public enum ByteEnum : byte { Last = byte.MaxValue }
    public enum SByteEnum : sbyte { First = sbyte.MinValue }
    public enum UIntEnum : uint { Last = uint.MaxValue }
    public enum LongEnum : long { First = long.MinValue, Last = long.MaxValue }
    public enum ULongEnum : ulong { Last = ulong.MaxValue }

    [TestMethod]
    [DynamicData( nameof( Values ) )]
    public void Constant_ShouldNotBeInTheClosure_WhenILCanHoldIt( object value )
    {
        var nullable = typeof( Nullable<> ).MakeGenericType( value.GetType() );

        foreach ( var compilerType in (CompilerType[]) [CompilerType.System, CompilerType.Hyperbee] )
        {
            foreach ( var type in (Type[]) [value.GetType(), nullable] )
            {
                var compiled = Lambda<Func<object>>( Convert( Constant( value, type ), typeof( object ) ) ).Compile( compilerType );

                Assert.AreEqual( 0, ClosureOf( compiled ).Constants!.Length );
                Assert.AreEqual( value.GetType(), compiled().GetType() );
                Assert.AreEqual( value, compiled() );

                // Equal decimals can have other digits: 1.0 and 1.00
                Assert.AreEqual( value.ToString(), compiled().ToString() );
            }

            // Declared as an object it has to stay the same object

            var boxed = Lambda<Func<object>>( Constant( value, typeof( object ) ) ).Compile( compilerType );

            Assert.AreSame( value, ClosureOf( boxed ).Constants!.Single() );
            Assert.AreSame( value, boxed() );
        }
    }

    [TestMethod]
    [DataRow( 2 )]
    [DataRow( 9 )]
    [DataRow( 10 )]
    [DataRow( 50 )]
    public void Constant_ShouldBeInTheClosureOnce_WhenItIsUsedAgain( int count )
    {
        // Equal is not enough: they have to be the same object. Each is used three times.

        var values = Enumerable.Range( 0, count ).Select( _ => new Always() ).ToArray();
        var used = Enumerable.Range( 0, count * 3 ).Select( i => values[i % count] ).ToArray();

        foreach ( var compilerType in (CompilerType[]) [CompilerType.System, CompilerType.Hyperbee] )
        {
            var compiled = Lambda<Func<object[]>>( NewArrayInit( typeof( object ), used.Select( value => Constant( value ) ) ) ).Compile( compilerType );

            Assert.AreEqual( count, ClosureOf( compiled ).Constants!.Length );

            var result = compiled();

            for ( var i = 0; i < used.Length; i++ )
                Assert.AreSame( used[i], result[i] );
        }
    }

    private sealed class Always
    {
        public override bool Equals( object? other ) => other is Always;
        public override int GetHashCode() => 1;
    }

    // Through reflection, because the reference assembly of .NET 10 doesn't have the type

    private static (object[]? Constants, object[]? Locals) ClosureOf( Delegate compiled )
    {
        var type = compiled.Target!.GetType();

        Assert.AreEqual( "System.Runtime.CompilerServices.Closure", type.FullName );

        return ((object[]?) type.GetField( "Constants" )!.GetValue( compiled.Target ), (object[]?) type.GetField( "Locals" )!.GetValue( compiled.Target ));
    }

    [TestMethod]
    [DataRow( true )]
    [DataRow( false )]
    public void ManyClosures_ShouldBind_WithAndWithoutThePrivateField( bool hasField )
    {
        // A closure is a copy of a delegate, made through a private field of .NET. A later .NET may not have
        // the field, so this loads a second compiler that looks for a name that doesn't exist.

        var image = File.ReadAllBytes( typeof( HyperbeeCompiler ).Assembly.Location );
        var name = Encoding.Unicode.GetBytes( "_target" );
        var index = image.AsSpan().IndexOf( name );

        Assert.IsTrue( index > 0 );
        Assert.AreEqual( -1, image.AsSpan( index + 1 ).IndexOf( name ), "The name must be in the compiler once." );

        if ( !hasField )
            Encoding.Unicode.GetBytes( "_absent" ).CopyTo( image, index );

        var compiler = new AssemblyLoadContext( "Compiler", isCollectible: true ).LoadFromStream( new MemoryStream( image ) );
        var isSupported = compiler.GetType( "Hyperbee.Expressions.Compiler.Lowering.DelegateCopier", throwOnError: true )!.GetProperty( "IsSupported" )!;

        Assert.AreEqual( hasField, isSupported.GetValue( null ) );

        var compile = compiler.GetType( typeof( HyperbeeCompiler ).FullName!, throwOnError: true )!
            .GetMethods()
            .Single( m => m.Name == nameof( HyperbeeCompiler.Compile ) && !m.IsGenericMethod );

        var list = Constant( new List<int> { 1, 2, 3 } );
        var make = (Func<int, Func<int, int>>) compile.Invoke( null, [Lambda<Func<int, Func<int, int>>>(
            Lambda<Func<int, int>>( AddAssign( X, Add( Y, Property( list, "Count" ) ) ), Y ), X ), null] )!;

        var made = Enumerable.Range( 0, Many ).Select( make ).ToArray();

        for ( var i = 0; i < Many; i++ )
        {
            Assert.AreEqual( made[0].Method, made[i].Method );
            Assert.AreEqual( i + 13, made[i]( 10 ) );
            Assert.AreEqual( i + 26, made[i]( 10 ) );
        }
    }

    [TestMethod]
    [DynamicData( nameof( Compilers ) )]
    public void ManyClosures_ShouldCombine( string compiler )
    {
        var totals = Parameter( typeof( int[] ), "totals" );
        var make = Run<Func<int[], int, Action>>( compiler, Lambda<Func<int[], int, Action>>(
            Lambda<Action>( AddAssign( ArrayAccess( totals, Constant( 0 ) ), X ) ), totals, X ) );

        var sum = new int[1];
        var made = Enumerable.Range( 0, Many ).Select( i => make( sum, i ) ).ToArray();
        var all = (Action) Delegate.Combine( made )!;

        all();
        Assert.AreEqual( Many * ( Many - 1 ) / 2, sum[0] );

        all -= made[^1];
        sum[0] = 0;
        all!();
        Assert.AreEqual( ( Many - 1 ) * ( Many - 2 ) / 2, sum[0] );
    }

    [TestMethod]
    [DataRow( CompilerType.System )]
    [DataRow( CompilerType.Hyperbee )]
    public void Closures_ShouldWork_AfterTheCodeThatMadeThemIsCollected( CompilerType compilerType )
    {
        var closures = MakeAndForget( compilerType );

        for ( var pass = 0; pass < 3; pass++ )
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();

            // Memory that was freed too early would now be used for these
            MakeAndForget( compilerType );

            for ( var i = 0; i < closures.Length; i++ )
                Assert.AreEqual( i + pass + 1, closures[i]() );
        }
    }

    [MethodImpl( MethodImplOptions.NoInlining )]
    private static Func<int>[] MakeAndForget( CompilerType compilerType ) =>
        [.. Enumerable.Range( 0, Many ).Select( i =>
        {
            // Keeps only the last closure of each lambda, not the first, which the last is made from
            var make = Lambda<Func<int, Func<int>>>( Lambda<Func<int>>( PreIncrementAssign( X ) ), X ).Compile( compilerType );
            return Enumerable.Range( 0, 5 ).Select( _ => make( i ) ).Last();
        } )];

    [TestMethod]
    [DynamicData( nameof( Compilers ) )]
    public void ManyClosures_ShouldTakeOtherTypes( string compiler )
    {
        var text = Parameter( typeof( string ), "text" );
        var amount = Parameter( typeof( decimal? ), "amount" );
        var concat = typeof( string ).GetMethod( nameof( string.Concat ), [typeof( object ), typeof( object )] )!;

        var make = Run<Func<string, Func<decimal?, string>>>( compiler, Lambda<Func<string, Func<decimal?, string>>>(
            Lambda<Func<decimal?, string>>( Assign( text, Call( concat, text, Convert( amount, typeof( object ) ) ) ), amount ), text ) );

        for ( var i = 0; i < Many; i++ )
        {
            var function = make( $"a{i}:" );

            Assert.AreEqual( $"a{i}:5", function( 5 ) );
            Assert.AreEqual( $"a{i}:5", function( null ) );
        }
    }

    [TestMethod]
    [DynamicData( nameof( Compilers ) )]
    public void ManyClosures_ShouldThrowTheSameException( string compiler )
    {
        var make = Run<Func<int, Func<int, int>>>( compiler, Lambda<Func<int, Func<int, int>>>( Lambda<Func<int, int>>( Divide( Y, PostDecrementAssign( X ) ), Y ), X ) );

        for ( var i = 0; i < Many; i++ )
        {
            var function = make( 1 );

            Assert.AreEqual( 8, function( 8 ) );
            Assert.ThrowsExactly<DivideByZeroException>( () => function( 8 ) );
            Assert.AreEqual( -8, function( 8 ) );
        }
    }

    [TestMethod]
    [DataRow( CompilerType.System )]
    [DataRow( CompilerType.Hyperbee )]
    public void ManyClosures_ShouldBindOnManyThreads( CompilerType compilerType )
    {
        var make = Lambda<Func<int, Func<int, int>>>( Lambda<Func<int, int>>( AddAssign( X, Y ), Y ), X ).Compile( compilerType );

        Parallel.For( 0, 10_000, i =>
        {
            var function = make( i );

            Assert.AreEqual( i + 1, function( 1 ) );
            Assert.AreEqual( i + 3, function( 2 ) );
        } );
    }

    [TestMethod]
    [DataRow( null, "lambda_method" )]
    [DataRow( "Doubled", "Doubled" )]
    public void Methods_ShouldHaveAName_InAStackTrace( string? name, string expected )
    {
        var fail = Throw( Constant( new InvalidOperationException() ), typeof( int ) );

        var direct = Lambda<Func<int>>( fail, name, null ).Compile( CompilerType.Hyperbee );
        var closure = Lambda<Func<int, Func<int>>>( Lambda<Func<int>>( Add( X, fail ), name, null ), X ).Compile( CompilerType.Hyperbee )( 1 );

        foreach ( var function in new[] { direct, closure } )
        {
            Assert.AreEqual( expected, function.Method.Name );

            var exception = Assert.ThrowsExactly<InvalidOperationException>( () => function() );
            StringAssert.Contains( exception.StackTrace, $"at {expected}(" );
        }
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
