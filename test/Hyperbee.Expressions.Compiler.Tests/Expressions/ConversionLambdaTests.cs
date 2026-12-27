using System.Linq.Expressions;
using System.Reflection;
using System.Reflection.Emit;
using Hyperbee.Expressions.Compiler.Tests.TestSupport;
using static System.Linq.Expressions.Expression;
using static Hyperbee.Expressions.ExpressionExtensions;

namespace Hyperbee.Expressions.Compiler.Tests.Expressions;

/// <summary>
/// The conversion of a <c>??</c>, and of an operator that assigns, is a lambda that is part of
/// the node. It can read and write the variables around it, as any lambda can.
/// </summary>
/// <remarks>
/// The interpreter is left out, because it gets some conversions of a nullable wrong.
/// </remarks>
[TestClass]
public class ConversionLambdaTests
{
    private static readonly Dictionary<string, (Func<Expression> Build, object Expected)> Cases = new()
    {
        ["reads a variable"] = (() => WithX( x => Convert( "abc", s => Add( x, Property( s, "Length" ) ) ) ), 8),
        ["reads a variable, null"] = (() => WithX( x => Convert( null, s => Add( x, Property( s, "Length" ) ) ) ), -1),
        ["reads only a variable"] = (() => WithX( x => Convert( "abc", _ => x ) ), 5),
        ["writes a variable"] = (() => WithX( x => Block( Convert( "abc", _ => AddAssign( x, Constant( 2 ) ) ), x ) ), 7),
        ["does not write a variable, null"] = (() => WithX( x => Block( Convert( null, _ => AddAssign( x, Constant( 2 ) ) ), x ) ), 5),
        ["variable is shared with a lambda"] = (() => WithX( x => Block(
            Run( PreIncrementAssign( x ) ), Convert( "abc", _ => PreIncrementAssign( x ) ), Run( PreIncrementAssign( x ) ) ) ), 8),
        ["lambda in the conversion reads its parameter"] = (() => Convert( "abc", s => Run( Property( s, "Length" ) ) ), 3),
        ["lambda in the conversion reads both"] = (() => WithX( x => Convert( "abc", s => Run( Add( x, Property( s, "Length" ) ) ) ) ), 8),
        ["lambda in the conversion reads its variable"] = (() => Convert( "abc", s =>
        {
            var y = Variable( typeof( int ), "y" );
            return Block( [y], Assign( y, Property( s, "Length" ) ), Run( AddAssign( y, Constant( 1 ) ) ), y );
        } ), 4),
        ["conversion in a lambda"] = (() => WithX( x => Run( Convert( "abc", s => Add( x, Property( s, "Length" ) ) ) ) ), 8),
        ["conversion in a conversion"] = (() => WithX( x => Convert( "abc", s => Convert( "de", t => Add( x, Add( Property( s, "Length" ), Property( t, "Length" ) ) ) ) ) ), 10),
        ["parameter hides a variable"] = (() =>
        {
            var s = Variable( typeof( string ), "s" );
            return Block( [s], Assign( s, Constant( "abcd" ) ),
                Add( Coalesce( Constant( "a" ), Constant( -1 ), Lambda<Func<string, int>>( Property( s, "Length" ), s ) ), Multiply( Constant( 10 ), Property( s, "Length" ) ) ) );
        }, 41),
        ["left side is the variable that the parameter hides"] = (() =>
        {
            var s = Variable( typeof( string ), "s" );
            return Block( [s], Assign( s, Constant( "abcd" ) ), Coalesce( s, Constant( -1 ), Lambda<Func<string, int>>( Property( s, "Length" ), s ) ) );
        }, 4),
        ["conversion throws in a try"] = (() => WithX( x => Add( x, Convert( "abc", _ => TryCatch(
            Throw( New( typeof( Exception ) ), typeof( int ) ), Catch( typeof( Exception ), x ) ) ) ) ), 10),
        ["nullable, takes the value"] = (() => WithX( x => FromNullable<int>( 3, n => Add( x, n ) ) ), 8),
        ["nullable, takes the value, null"] = (() => WithX( x => FromNullable<int>( null, n => Add( x, n ) ) ), -1),
        ["nullable, takes the nullable"] = (() => WithX( x => FromNullable<int?>( 3, n => Add( x, Property( n, "Value" ) ) ) ), 8),
        ["nullable, takes the nullable, null"] = (() => WithX( x => FromNullable<int?>( null, n => Add( x, Property( n, "Value" ) ) ) ), -1),
        ["nullable of a struct with no equality"] = (() =>
        {
            var p = Parameter( typeof( Plain ), "p" );
            return Coalesce( Constant( new Plain( 3 ), typeof( Plain? ) ), Constant( -1 ), Lambda<Func<Plain, int>>( Field( p, "Value" ), p ) );
        }, 3),
        ["type with its own equality"] = (() =>
        {
            var p = Parameter( typeof( AlwaysEqual ), "p" );
            return Coalesce( Constant( new AlwaysEqual() ), Constant( -1 ), Lambda<Func<AlwaysEqual, int>>( Constant( 1 ), p ) );
        }, 1),
        ["takes a base type"] = (() =>
        {
            var o = Parameter( typeof( object ), "o" );
            return Coalesce( Constant( "abc" ), Constant( "none" ), Lambda<Func<object, string>>( Call( o, "ToString", null ), o ) );
        }, "abc"),
        ["left side runs once"] = (() => WithX( x => Block(
            Coalesce( Call( PreIncrementAssign( x ), "ToString", null ), Constant( -1 ), Lambda<Func<string, int>>( x, Parameter( typeof( string ) ) ) ), x ) ), 6),
        ["variable of a foreach"] = (() =>
        {
            var y = Variable( typeof( int ), "y" );
            var sum = Variable( typeof( int ), "sum" );
            return Block( [sum], ForEach( Constant( new[] { 1, 2, 3 } ), y, AddAssign( sum, Convert( "abc", _ => Multiply( y, y ) ) ) ), sum );
        }, 14),
        ["foreach in the conversion"] = (() => WithX( x => Convert( "abc", _ => Block(
            ForEach( Constant( new[] { 1, 2 } ), Variable( typeof( int ), "y" ), AddAssign( x, Constant( 1 ) ) ), x ) ) ), 7),
        ["async"] = (() => WithX( x => Await( BlockAsync( Pause(), Convert( "abc", s => Add( x, Property( s, "Length" ) ) ) ) ) ), 8),

        // An operator that assigns converts the result before it stores it

        ["assigning operator reads a variable"] = (() => WithX( x => AddThenConvert( v => Add( x, v ) ) ), 8),
        ["assigning operator, lambda in the conversion reads its parameter"] = (() => AddThenConvert( v => Run( Multiply( v, Constant( 2 ) ) ) ), 6),
        ["assigning operator, lambda in the conversion reads both"] = (() => WithX( x => AddThenConvert( v => Run( Add( x, v ) ) ) ), 8)
    };

    public static IEnumerable<object[]> Data =>
        from name in Cases.Keys
        from compiler in new[] { CompilerType.System, CompilerType.Hyperbee }
        select new object[] { name, compiler };

    public static IEnumerable<object[]> Names => Cases.Keys.Select( name => new object[] { name } );

    [TestMethod]
    [DynamicData( nameof( Data ) )]
    public void Conversion_ShouldRunAsPartOfTheNode( string name, CompilerType compiler )
    {
        var (build, expected) = Cases[name];

        Assert.AreEqual( expected, Lambda<Func<object>>( Expression.Convert( build(), typeof( object ) ) ).Compile( compiler )() );
    }

    [TestMethod]
    [DynamicData( nameof( Names ) )]
    public void Conversion_ShouldRunInAMethod( string name )
    {
        var (build, expected) = Cases[name];

        var type = AssemblyBuilder.DefineDynamicAssembly( new AssemblyName( "Conversion" ), AssemblyBuilderAccess.Run )
            .DefineDynamicModule( "m" ).DefineType( "T", TypeAttributes.Public );
        var method = type.DefineMethod( "Run", MethodAttributes.Public | MethodAttributes.Static, typeof( object ), Type.EmptyTypes );

        // Constants that only memory can hold come from a method instead

        var body = new WithoutObjects().Visit( build() );
        HyperbeeCompiler.CompileToMethod( Lambda<Func<object>>( Expression.Convert( body, typeof( object ) ) ), method );

        Assert.AreEqual( expected, type.CreateType().GetMethod( "Run" )!.Invoke( null, null ) );
    }

    // --- Parts of the trees ---

    public static int Plus( int left, int right ) => left + right;
    public static int Apply( Func<int> function ) => function();
    public static int[] Numbers( int count ) => [.. Enumerable.Range( 1, count )];
    public static Plain? MakePlain( int value ) => new Plain( value );

    private static Expression Run( Expression body ) => Call( typeof( ConversionLambdaTests ), nameof( Apply ), null, Lambda<Func<int>>( body ) );
    private static Expression Pause() => Await( Call( typeof( Task ), "Delay", null, Constant( 1 ) ) );

    private static Expression WithX( Func<ParameterExpression, Expression> body )
    {
        var x = Variable( typeof( int ), "x" );
        return Block( [x], Assign( x, Constant( 5 ) ), body( x ) );
    }

    private static Expression Convert( string? left, Func<ParameterExpression, Expression> conversion )
    {
        var s = Parameter( typeof( string ), "s" );
        return Coalesce( Constant( left, typeof( string ) ), Constant( -1 ), Lambda<Func<string, int>>( conversion( s ), s ) );
    }

    private static Expression FromNullable<T>( int? left, Func<ParameterExpression, Expression> conversion )
    {
        var n = Parameter( typeof( T ), "n" );
        return Coalesce( Constant( left, typeof( int? ) ), Constant( -1 ), Lambda<Func<T, int>>( conversion( n ), n ) );
    }

    private static Expression AddThenConvert( Func<ParameterExpression, Expression> conversion )
    {
        var target = Variable( typeof( int ), "target" );
        var v = Parameter( typeof( int ), "v" );
        return Block( [target], Assign( target, Constant( 1 ) ), AddAssign( target, Constant( 2 ), typeof( ConversionLambdaTests ).GetMethod( nameof( Plus ) ), Lambda<Func<int, int>>( conversion( v ), v ) ), target );
    }

    private sealed class WithoutObjects : ExpressionVisitor
    {
        protected override Expression VisitConstant( ConstantExpression node ) => node.Value switch
        {
            int[] numbers => Call( typeof( ConversionLambdaTests ), nameof( Numbers ), null, Constant( numbers.Length ) ),
            Plain plain => Call( typeof( ConversionLambdaTests ), nameof( MakePlain ), null, Constant( plain.Value ) ),
            AlwaysEqual => New( typeof( AlwaysEqual ) ),
            _ => node
        };
    }

    public readonly struct Plain( int value )
    {
        public readonly int Value = value;
    }

    // Says that it is equal to everything, null too

    public sealed class AlwaysEqual
    {
        public static bool operator ==( AlwaysEqual? left, AlwaysEqual? right ) => true;
        public static bool operator !=( AlwaysEqual? left, AlwaysEqual? right ) => false;
        public override bool Equals( object? obj ) => true;
        public override int GetHashCode() => 0;
    }
}
