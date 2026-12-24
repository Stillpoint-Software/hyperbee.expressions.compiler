using System.Linq.Expressions;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.Loader;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using static System.Linq.Expressions.Expression;
using static Hyperbee.Expressions.ExpressionExtensions;

namespace Hyperbee.Expressions.Compiler.Tests.Expressions;

// Each case is compiled into an assembly that is saved, loaded again and run. The answer is
// the one Compile() gives. A second pass emits into an assembly that stays in memory.

[TestClass]
public class CompileToFileTests
{
    private static readonly Dictionary<string, Func<Expression>> Cases = new()
    {
        // values that IL can't hold directly
        ["decimal"] = () => Constant( 12.50m ),
        ["negative decimal"] = () => Constant( -0.05m ),
        ["largest decimal"] = () => Constant( decimal.MaxValue ),
        ["decimal as object"] = () => Constant( 1.5m, typeof( object ) ),
        ["nullable decimal"] = () => Constant( 1.5m, typeof( decimal? ) ),
        ["enum"] = () => Constant( DayOfWeek.Friday ),
        ["enum as object"] = () => Constant( DayOfWeek.Friday, typeof( object ) ),
        ["enum over byte"] = () => Constant( ByteEnum.Large ),
        ["nullable enum"] = () => Constant( DayOfWeek.Friday, typeof( DayOfWeek? ) ),
        ["type"] = () => Constant( typeof( List<int> ), typeof( Type ) ),
        ["date"] = () => Constant( new DateTime( 2026, 12, 23, 4, 5, 6, DateTimeKind.Utc ) ),
        ["local date kind"] = () => Property( Constant( new DateTime( 5, DateTimeKind.Local ) ), "Kind" ),
        ["date and offset"] = () => Constant( new DateTimeOffset( 2026, 12, 23, 4, 5, 6, TimeSpan.FromHours( -8 ) ) ),
        ["time span"] = () => Constant( TimeSpan.FromMilliseconds( 1234 ) ),
        ["guid"] = () => Constant( new Guid( "0f8fad5b-d9cb-469f-a165-70867728950e" ) ),
        ["null"] = () => Constant( null, typeof( string ) ),

        // const members
        ["const number"] = () => Field( null, typeof( int ), "MaxValue" ),
        ["const text"] = () => Field( null, typeof( Holder ), "Text" ),
        ["const null"] = () => Field( null, typeof( Holder ), "Nothing" ),
        ["const enum"] = () => Call( Convert( Field( null, typeof( DayOfWeek ), "Friday" ), typeof( object ) ), "ToString", null ),

        // statements
        ["loop"] = () => Loop4(),
        ["list initializer"] = () => Call( typeof( string ), "Join", [typeof( int )], Constant( "," ), Convert( Numbers(), typeof( IEnumerable<int> ) ) ),
        ["try as a value"] = () => Add( Constant( 1 ), TryCatch( Block( Throw( New( typeof( Exception ) ) ), Constant( 2 ) ), Catch( typeof( Exception ), Constant( 3 ) ) ) ),
        ["coalesce with a conversion"] = () => CoalesceWith( "abc" ),
        ["coalesce with a conversion, null"] = () => CoalesceWith( null ),
        ["coalesce a nullable with a conversion"] = CoalesceNullable,

        // lambdas
        ["lambda"] = () => Invoke( Local( Doubler() ), Constant( 4 ) ),
        ["lambda as an argument"] = () => Call( typeof( Enumerable ), "Sum", [typeof( int )], Numbers(), Doubler() ),
        ["lambda that changes a variable"] = ChangesVariable,
        ["lambda in a lambda"] = LambdaInLambda,
        ["lambda in a loop"] = LambdaInLoop,
        ["lambda reads a caught exception"] = CaughtException,

        // blocks
        ["async"] = () => Await( BlockAsync( Constant( 7 ) ) ),
        ["async with no result"] = () => Block( Await( BlockAsync( Pause() ) ), Constant( 1 ) ),
        ["async result"] = () => Await( BlockAsync( Pause(), Add( Await( Call( typeof( Task ), "FromResult", [typeof( int )], Constant( 3 ) ) ), Constant( 1 ) ) ) ),
        ["async custom awaitable"] = () => Await( BlockAsync( Await( Call( typeof( Task ), "Yield", null ) ), Constant( 5 ) ) ),
        ["async catches"] = () => Await( BlockAsync( TryCatch( Block( Pause(), Throw( New( typeof( Exception ) ) ), Constant( 1 ) ), Catch( typeof( Exception ), Constant( 2 ) ) ) ) ),
        ["async changes a variable"] = AsyncChangesVariable,
        ["async with a lambda"] = AsyncWithLambda,
        ["async in a lambda"] = AsyncInLambda,
        ["async in async"] = AsyncInAsync,
        ["enumerable"] = () => Total( BlockEnumerable( YieldReturn( Constant( 1 ) ), YieldReturn( Constant( 2 ) ) ) ),
        ["enumerable twice"] = EnumerableTwice,
        ["enumerable with a lambda"] = EnumerableWithLambda,
        ["enumerable in async"] = EnumerableInAsync
    };

    public static IEnumerable<object[]> CaseNames => Cases.Keys.Select( name => new object[] { name } );

    [TestMethod]
    [DynamicData( nameof( CaseNames ) )]
    public void CompileToMethod_ShouldRun_FromASavedFile( string name )
    {
        var body = Cases[name]();
        var assembly = new PersistedAssemblyBuilder( new AssemblyName( "Saved" ), typeof( object ).Assembly );
        var type = Define( assembly.DefineDynamicModule( "Saved" ), body );

        type.CreateType();

        using var file = new MemoryStream();
        assembly.Save( file );
        file.Position = 0;

        var context = new AssemblyLoadContext( name, isCollectible: true );
        var saved = context.LoadFromStream( file );

        Assert.AreEqual( Expected( name ), Run( saved.GetType( "Program" )! ) );
        Assert.IsFalse( saved.GetReferencedAssemblies().Any( reference => reference.Name!.StartsWith( "Runtime" ) ), "The file refers to a type in memory." );

        context.Unload();
    }

    [TestMethod]
    [DynamicData( nameof( CaseNames ) )]
    public void CompileToMethod_ShouldRun_InMemory( string name )
    {
        var assembly = AssemblyBuilder.DefineDynamicAssembly( new AssemblyName( "InMemory" ), AssemblyBuilderAccess.Run );
        var type = Define( assembly.DefineDynamicModule( "InMemory" ), Cases[name]() );

        Assert.AreEqual( Expected( name ), Run( type.CreateType() ) );
    }

    [TestMethod]
    public void CompileToMethod_ShouldNotShareAStateMachine_WithCompile()
    {
        // The same tree, compiled both ways in both orders

        var block = Await( BlockAsync( Pause(), Constant( 7 ) ) );

        Assert.AreEqual( 7, Lambda<Func<int>>( block ).Compile()() );
        Assert.AreEqual( 7, Save( block ) );
        Assert.AreEqual( 7, HyperbeeCompiler.Compile( Lambda<Func<int>>( block ) )() );
        Assert.AreEqual( 7, Save( block ) );
    }

    [TestMethod]
    public void CompileToMethod_ShouldAllowTwoMethodsWithOneName_ToHaveLambdas()
    {
        var assembly = AssemblyBuilder.DefineDynamicAssembly( new AssemblyName( "InMemory" ), AssemblyBuilderAccess.Run );
        var type = assembly.DefineDynamicModule( "InMemory" ).DefineType( "Program", TypeAttributes.Public );

        var x = Parameter( typeof( int ) );
        var body = Call( typeof( Enumerable ), "Sum", [typeof( int )], Numbers(), Doubler() );

        HyperbeeCompiler.CompileToMethod( Lambda( body ), type.DefineMethod( "Main", MethodAttributes.Public | MethodAttributes.Static, typeof( int ), [] ) );
        HyperbeeCompiler.CompileToMethod( Lambda( Add( x, body ), x ), type.DefineMethod( "Main", MethodAttributes.Public | MethodAttributes.Static, typeof( int ), [typeof( int )] ) );

        var created = type.CreateType();

        Assert.AreEqual( 12, created.GetMethod( "Main", [] )!.Invoke( null, [] ) );
        Assert.AreEqual( 13, created.GetMethod( "Main", [typeof( int )] )!.Invoke( null, [1] ) );
    }

    [TestMethod]
    public void CompileToMethod_ShouldSayWhichConstant_CannotBeWritten()
    {
        var list = new List<int>();
        var error = Assert.ThrowsExactly<NotSupportedException>( () => Save( Property( Constant( list ), "Count" ) ) );

        Assert.Contains( "System.Collections.Generic.List`1[System.Int32]", error.Message );
    }

    [TestMethod]
    public void CompileToMethod_ShouldRefuseAnExpressionTree()
    {
        var error = Assert.ThrowsExactly<NotSupportedException>( () => Save( Property( Quote( Doubler() ), "NodeType" ) ) );

        Assert.Contains( "An expression tree can't be written to a method.", error.Message );
    }

    [TestMethod]
    public void TryCompileToMethod_ShouldLeaveTheTypeUsable_AfterALambdaFails()
    {
        var assembly = AssemblyBuilder.DefineDynamicAssembly( new AssemblyName( "InMemory" ), AssemblyBuilderAccess.Run );
        var type = assembly.DefineDynamicModule( "InMemory" ).DefineType( "Program", TypeAttributes.Public );
        var method = type.DefineMethod( "Main", MethodAttributes.Public | MethodAttributes.Static, typeof( int ), [] );

        var bad = Invoke( Local( Lambda<Func<int, int>>( Property( Constant( new List<int>() ), "Count" ), Parameter( typeof( int ) ) ) ), Constant( 1 ) );

        Assert.IsFalse( HyperbeeCompiler.TryCompileToMethod( Lambda( bad ), method ) );

        HyperbeeCompiler.CompileToMethod( Lambda( Constant( 3 ) ), method );
        Assert.AreEqual( 3, type.CreateType().GetMethod( "Main" )!.Invoke( null, [] ) );
    }

    // --- Helpers ---

    private static object? Expected( string name ) => Lambda( Cases[name]() ).Compile().DynamicInvoke();

    private static object? Run( Type type ) => type.GetMethod( "Main" )!.Invoke( null, null );

    private static TypeBuilder Define( ModuleBuilder module, Expression body )
    {
        var type = module.DefineType( "Program", TypeAttributes.Public | TypeAttributes.Abstract | TypeAttributes.Sealed );
        var method = type.DefineMethod( "Main", MethodAttributes.Public | MethodAttributes.Static, body.Type, [] );

        HyperbeeCompiler.CompileToMethod( Lambda( body ), method );

        return type;
    }

    private static object? Save( Expression body )
    {
        var assembly = new PersistedAssemblyBuilder( new AssemblyName( "Saved" ), typeof( object ).Assembly );
        Define( assembly.DefineDynamicModule( "Saved" ), body ).CreateType();

        using var file = new MemoryStream();
        assembly.Save( file );
        file.Position = 0;

        return Run( new AssemblyLoadContext( "Saved" ).LoadFromStream( file ).GetType( "Program" )! );
    }

    private static Expression Pause() => Await( Call( typeof( Task ), "Delay", null, Constant( 1 ) ) );

    private static Expression Numbers() => ListInit( New( typeof( List<int> ) ), Constant( 1 ), Constant( 2 ), Constant( 3 ) );

    private static Expression Total( Expression numbers ) => Call( typeof( Enumerable ), "Sum", null, numbers );

    private static LambdaExpression Doubler()
    {
        var x = Parameter( typeof( int ), "x" );
        return Lambda<Func<int, int>>( Multiply( x, Constant( 2 ) ), x );
    }

    // A lambda that is invoked in place is inlined, so this keeps it a delegate

    private static Expression Local( LambdaExpression lambda )
    {
        var f = Variable( lambda.Type, "f" );
        return Block( [f], Assign( f, lambda ), f );
    }

    private static Expression Loop4()
    {
        var i = Variable( typeof( int ), "i" );
        var done = Label( typeof( int ) );

        return Block( [i], Loop( IfThenElse( LessThan( i, Constant( 4 ) ), PreIncrementAssign( i ), Break( done, i ) ), done ) );
    }

    private static Expression CoalesceWith( string? value )
    {
        var text = Parameter( typeof( string ), "text" );
        return Coalesce( Constant( value, typeof( string ) ), Constant( -1 ), Lambda<Func<string, int>>( Property( text, "Length" ), text ) );
    }

    private static Expression CoalesceNullable()
    {
        var number = Parameter( typeof( int ), "number" );
        return Coalesce( Constant( 4, typeof( int? ) ), Constant( -1L ), Lambda<Func<int, long>>( Convert( Add( number, Constant( 1 ) ), typeof( long ) ), number ) );
    }

    private static Expression ChangesVariable()
    {
        var t = Variable( typeof( int ), "t" );
        var x = Parameter( typeof( int ), "x" );
        var f = Variable( typeof( Action<int> ), "f" );

        return Block( [t, f],
            Assign( f, Lambda<Action<int>>( AddAssign( t, x ), x ) ),
            Invoke( f, Constant( 2 ) ),
            Assign( t, Multiply( t, Constant( 10 ) ) ),
            Invoke( f, Constant( 3 ) ),
            t );
    }

    private static Expression LambdaInLambda()
    {
        var a = Parameter( typeof( int ), "a" );
        var b = Parameter( typeof( int ), "b" );

        return Invoke( Invoke( Local( Lambda<Func<int, Func<int, int>>>( Lambda<Func<int, int>>( Subtract( a, b ), b ), a ) ), Constant( 9 ) ), Constant( 4 ) );
    }

    private static Expression LambdaInLoop()
    {
        // Each turn has its own k, and every lambda keeps the one from its turn

        var i = Variable( typeof( int ), "i" );
        var k = Variable( typeof( int ), "k" );
        var list = Variable( typeof( List<Func<int>> ), "list" );
        var f = Parameter( typeof( Func<int> ), "f" );
        var done = Label();

        return Block( [i, list],
            Assign( list, New( typeof( List<Func<int>> ) ) ),
            Loop( Block( [k],
                IfThen( Equal( i, Constant( 3 ) ), Break( done ) ),
                Assign( k, Multiply( i, Constant( 10 ) ) ),
                Call( list, "Add", null, Lambda<Func<int>>( k ) ),
                PreIncrementAssign( i ) ), done ),
            Call( typeof( Enumerable ), "Sum", [typeof( Func<int> )], list, Lambda<Func<Func<int>, int>>( Invoke( f ), f ) ) );
    }

    private static Expression CaughtException()
    {
        var e = Parameter( typeof( Exception ), "e" );

        return TryCatch(
            Block( Throw( New( typeof( Exception ).GetConstructor( [typeof( string )] )!, Constant( "text" ) ) ), Constant( 0 ) ),
            Catch( e, Invoke( Local( Lambda<Func<int>>( Property( Property( e, "Message" ), "Length" ) ) ) ) ) );
    }

    private static Expression AsyncChangesVariable()
    {
        var k = Variable( typeof( int ), "k" );
        return Block( [k], Assign( k, Constant( 2 ) ), Await( BlockAsync( Pause(), AddAssign( k, Constant( 5 ) ) ) ), k );
    }

    private static Expression AsyncWithLambda()
    {
        var k = Variable( typeof( int ), "k" );
        return Await( BlockAsync( [k], Assign( k, Constant( 2 ) ), Pause(), Invoke( Local( Lambda<Func<int>>( AddAssign( k, Constant( 5 ) ) ) ) ), Pause(), k ) );
    }

    private static Expression AsyncInLambda()
    {
        var x = Parameter( typeof( int ), "x" );
        return Await( Invoke( Local( Lambda<Func<int, Task<int>>>( BlockAsync( Pause(), Add( x, Constant( 1 ) ) ), x ) ), Constant( 4 ) ) );
    }

    private static Expression AsyncInAsync()
    {
        var k = Variable( typeof( int ), "k" );
        var j = Variable( typeof( int ), "j" );

        return Await( BlockAsync( [k],
            Assign( k, Constant( 1 ) ),
            Await( BlockAsync( [j],
                Assign( j, Constant( 3 ) ),
                Pause(),
                Await( BlockAsync( Pause(), Assign( k, Add( k, j ) ) ) ) ) ),
            k ) );
    }

    private static Expression EnumerableTwice()
    {
        // Each pass starts again

        var k = Variable( typeof( int ), "k" );
        var e = Variable( typeof( IEnumerable<int> ), "e" );

        return Block( [k, e],
            Assign( k, Constant( 5 ) ),
            Assign( e, BlockEnumerable( YieldReturn( k ), YieldReturn( Constant( 2 ) ) ) ),
            Add( Total( e ), Total( e ) ) );
    }

    private static Expression EnumerableWithLambda()
    {
        var k = Variable( typeof( int ), "k" );
        return Total( BlockEnumerable( [k], Assign( k, Constant( 2 ) ), YieldReturn( Invoke( Local( Lambda<Func<int>>( k ) ) ) ), YieldReturn( k ) ) );
    }

    private static Expression EnumerableInAsync()
    {
        var k = Variable( typeof( int ), "k" );
        return Await( BlockAsync( [k], Assign( k, Constant( 2 ) ), Pause(), Total( BlockEnumerable( YieldReturn( k ), YieldReturn( Add( k, Constant( 1 ) ) ) ) ) ) );
    }

    public enum ByteEnum : byte { Large = 200 }

    public static class Holder
    {
        public const string Text = "text";
        public const string? Nothing = null;
    }
}
