using System.Linq.Expressions;
using System.Reflection;
using static System.Linq.Expressions.Expression;

namespace Hyperbee.Expressions.Compiler.Tests.Comparison;

/// <summary>
/// Makes every kind of expression with every type, runs it with every sample value, and compares the
/// result with .NET's. A bug is often in one combination only, which no test names.
/// </summary>
[TestClass]
public class TypeComparisonTests
{
    private static readonly ExpressionType[] Operators = Enum.GetValues<ExpressionType>();

    private static readonly ExpressionType[] Binary = Operators.Where( IsBinary ).ToArray();

    private static bool IsBinary( ExpressionType type ) => type is
        ExpressionType.Add or ExpressionType.AddChecked or ExpressionType.Subtract or ExpressionType.SubtractChecked or
        ExpressionType.Multiply or ExpressionType.MultiplyChecked or ExpressionType.Divide or ExpressionType.Modulo or ExpressionType.Power or
        ExpressionType.And or ExpressionType.Or or ExpressionType.ExclusiveOr or ExpressionType.AndAlso or ExpressionType.OrElse or
        ExpressionType.LeftShift or ExpressionType.RightShift or
        ExpressionType.Equal or ExpressionType.NotEqual or ExpressionType.LessThan or ExpressionType.LessThanOrEqual or
        ExpressionType.GreaterThan or ExpressionType.GreaterThanOrEqual;

    // Where an expression can be. What is on the stack around it, and what its value is for, both change the code.
    // The first three make the most difference, so the longest lists of programs use only those.

    private static readonly (string Name, Func<Expression, Expression> Make)[] Contexts =
    [
        ("alone", x => x),
        ("as a condition", x => Condition( x, Constant( 1 ), Constant( 2 ) )),
        ("as an argument", x => Call( Calls.Method( "Join" ), Constant( 1 ), Convert( x, typeof( object ) ), Constant( "last" ) )),
        ("in a try, as an argument", x => Call( Calls.Method( "Join" ), Trace.Of( Constant( 1 ) ), TryFinally( Convert( x, typeof( object ) ), Trace.Of( Constant( 2 ) ) ), Constant( "last" ) )),
        ("in a lambda", x => Invoke( Condition( Trace.Of( Constant( true ) ), Lambda( x ), Default( Lambda( x ).Type ) ) )),
        ("without its value", x => Block( x, Constant( 1 ) )),
        ("as the opposite condition", x => Condition( Not( x ), Constant( 1 ), Constant( 2 ) )),
        ("in a loop", LoopOnce)
    ];

    private static Expression LoopOnce( Expression value )
    {
        var done = Label( value.Type, "done" );
        return Loop( Break( done, value ), done );
    }

    [TestMethod]
    public void Conversions() => ForEachType( 10_000, ( comparer, from ) =>
    {
        foreach ( var to in Samples.Types )
        {
            var value = Parameter( from, "value" );
            var other = Parameter( to, "other" );
            var values = Inputs( from );

            var name = $"{Samples.NameOf( from )} to {Samples.NameOf( to )}";

            foreach ( var kind in new[] { ExpressionType.Convert, ExpressionType.ConvertChecked, ExpressionType.TypeAs, ExpressionType.Unbox } )
            {
                InContexts( comparer, $"{kind} {name}", () => MakeUnary( kind, value, to ), [value], values );
                comparer.Compare( $"{kind} {name}, and back", () => Lambda( MakeUnary( kind, MakeUnary( kind, value, to ), from ), value ), values );
            }

            InContexts( comparer, $"TypeIs {name}", () => TypeIs( value, to ), [value], values );
            InContexts( comparer, $"TypeEqual {name}", () => TypeEqual( value, to ), [value], values );
            InContexts( comparer, $"Coalesce {name}", () => Coalesce( value, other ), [value, other], Inputs( from, to ) );

            var found = Parameter( Nullable.GetUnderlyingType( from ) ?? from, "found" );
            InContexts( comparer, $"Coalesce {name}, converted", () => Coalesce( value, other, Lambda( Convert( found, to ), found ) ), [value, other], Inputs( from, to ), count: 3 );
        }
    } );

    [TestMethod]
    public void UnaryOperators() => ForEachType( 2_000, ( comparer, type ) =>
    {
        foreach ( var kind in Operators )
        {
            var value = Parameter( type, "value" );

            InContexts( comparer, $"{kind} {Samples.NameOf( type )}", () => MakeUnary( kind, value, null! ), [value], Inputs( type ) );
            comparer.Compare( $"{kind} {Samples.NameOf( type )}, then the variable", () => Lambda( Both( MakeUnary( kind, value, null! ), value ), value ), Inputs( type ) );

            foreach ( var constant in Samples.Of( type ) )
                comparer.Compare( $"{kind} {Samples.NameOf( type )} constant {constant}", () => Lambda( MakeUnary( kind, Constant( constant, type ), null! ) ) );
        }
    } );

    [TestMethod]
    public void BinaryOperators() => ForEachType( 10_000, ( comparer, type ) =>
    {
        foreach ( var rightType in Related( type ) )
        foreach ( var kind in Binary )
        foreach ( var lift in new[] { false, true } )
        {
            var left = Parameter( type, "left" );
            var right = Parameter( rightType, "right" );
            var name = $"{Samples.NameOf( type )} {kind} {Samples.NameOf( rightType )}{( lift ? " lifted to null" : "" )}";

            InContexts( comparer, name, () => MakeBinary( kind, left, right, lift, null ), [left, right], Inputs( type, rightType ) );

            InContexts( comparer, $"{name}, traced", () => MakeBinary( kind, Trace.Of( left ), Trace.Of( right ), lift, null ), [left, right], Inputs( type, rightType ) );

            // a constant on one side, which the compiler may have a shorter program for

            foreach ( var constant in Samples.Of( rightType ).Take( 3 ).Concat( Samples.Of( rightType ).TakeLast( 2 ) ).Distinct() )
            {
                InContexts( comparer, $"{name} constant {constant}", () => MakeBinary( kind, left, Constant( constant, rightType ), lift, null ), [left], Inputs( type ), count: 3 );
                InContexts( comparer, $"constant {constant} {name}", () => MakeBinary( kind, Constant( constant, rightType ), left, lift, null ), [left], Inputs( type ), count: 3 );
            }
        }
    } );

    [TestMethod]
    public void Assignments() => ForEachType( 10_000, ( comparer, type ) =>
    {
        foreach ( var place in Places( type ) )
        {
            var value = Parameter( type, "value" );
            var name = $"{place.Name} of {Samples.NameOf( type )}";

            Expression In( Func<Expression, Expression> change ) =>
                Block( [place.Variable], Assign( place.Variable, place.Create ), Assign( place.Target(), value ), Both( change( place.Target() ), place.Variable, place.Target() ) );

            comparer.Compare( $"read {name}", () => Lambda( In( x => x ), value ), Inputs( type ) );
            comparer.Compare( $"pass {name} by reference", () => Lambda( In( x => Call( Calls.Method( "Set", type ), x, Default( type ) ) ), value ), Inputs( type ) );
            comparer.Compare( $"pass {name} for out", () => Lambda( In( x => Block( Call( Calls.Method( "Clear", type ), x ), Constant( 1 ) ) ), value ), Inputs( type ) );
            comparer.Compare( $"pass {name} read only", () => Lambda( In( x => Call( Calls.Method( "ReadIn", type ), x ) ), value ), Inputs( type ) );
            comparer.Compare( $"pass {name} twice", () => Lambda( In( x => Call( Calls.Method( "Swap", type ), x, x ) ), value ), Inputs( type ) );
            comparer.Compare( $"assign {name} in a try", () => Lambda( In( x => Assign( x, TryFinally( value, Trace.Of( Constant( 1 ) ) ) ) ), value ), Inputs( type ) );
            comparer.Compare( $"coalesce {name}", () => Lambda( In( x => Coalesce( x, value ) ), value ), Inputs( type ) );
            comparer.Compare( $"call on {name}", () => Lambda( In( x => Call( x, typeof( object ).GetMethod( "ToString" )! ) ), value ), Inputs( type ) );
            comparer.Compare( $"next of {name}", () => Lambda( In( x => Call( x, "Next", null ) ), value ), Inputs( type ) );
            comparer.Compare( $"next of {name} by interface", () => Lambda( In( x => Call( x, typeof( ICounter ).GetMethod( "Next" )! ) ), value ), Inputs( type ) );
            comparer.Compare( $"field of {name}", () => Lambda( In( x => AddAssign( Field( x, "Value" ), Constant( 2 ) ) ), value ), Inputs( type ) );
            comparer.Compare( $"HasValue of {name}", () => Lambda( In( x => Property( x, "HasValue" ) ), value ), Inputs( type ) );
            comparer.Compare( $"Value of {name}", () => Lambda( In( x => Property( x, "Value" ) ), value ), Inputs( type ) );

            foreach ( var kind in Operators )
            {
                comparer.Compare( $"{kind} {name}", () => Lambda( In( x => MakeUnary( kind, x, null! ) ), value ), Inputs( type ) );

                if ( !kind.ToString().Contains( "Assign" ) || kind == ExpressionType.Assign )
                    continue;

                foreach ( var rightType in new[] { type, typeof( int ) }.Distinct() )
                foreach ( var right in Samples.Of( rightType ).Skip( 1 ).Take( 2 ) )
                    comparer.Compare( $"{kind} {name} by {Samples.NameOf( rightType )} {right}", () => Lambda( In( x => MakeBinary( kind, x, Constant( right, rightType ) ) ), value ), Inputs( type ) );
            }
        }
    } );

    [TestMethod]
    public void Values() => ForEachType( 1_500, ( comparer, type ) =>
    {
        var value = Parameter( type, "value" );
        var variable = Variable( type, "variable" );
        var done = Label( type, "done" );
        var name = Samples.NameOf( type );

        // Every type has each of these, but for those that say otherwise

        void Compare( string what, Func<Expression> make, bool exists = true )
        {
            comparer.Compare( $"{what} {name}", () => Lambda( make(), value ), Inputs( type ), exists );
            InContexts( comparer, $"{what} {name}", make, [value], Inputs( type ) );

            // the same with a constant, which is written into the program in its own way

            foreach ( var constant in Samples.Of( type ) )
                comparer.Compare( $"{what} {name} constant {constant}", () => Lambda( new Replace( value, Constant( constant, type ) ).Visit( make() ) ), exists: exists );
        }

        Compare( "value", () => value );
        Compare( "array of", () => NewArrayInit( type, value, Default( type ), value ) );
        Compare( "list of", () => ListInit( New( typeof( List<> ).MakeGenericType( type ) ), value, Default( type ) ) );
        Compare( "throw or", () => TryCatch( Condition( Trace.Of( Equal( value, value ) ), Throw( New( typeof( Exception ) ), type ), value ), Catch( typeof( Exception ), value ) ), exists: false );
        Compare( "caught", () => TryCatch( Block( Throw( New( typeof( Exception ) ) ), Default( type ) ), Catch( typeof( Exception ), value ) ) );
        Compare( "jump with", () => Block( TryFinally( Return( done, value ), Trace.Of( Constant( 1 ) ) ), Label( done, Default( type ) ) ) );
        Compare( "jump from an argument with", () => Block( Call( Calls.Method( "Join" ), Constant( 1 ), Convert( Return( done, value, type ), typeof( object ) ), Constant( "" ) ), Label( done, Default( type ) ) ) );
        Compare( "generic call with", () => Call( Calls.Method( "Same", type ), value ) );
        Compare( "by reference", () => Call( Calls.Method( "Read", type ), value ) );
        Compare( "read only", () => Call( Calls.Method( "ReadIn", type ), value ) );
        Compare( "captured", () => Block( [variable], Assign( variable, value ), Invoke( Condition( Constant( true ), Lambda( Assign( variable, Default( type ) ) ), Default( Lambda( value ).Type ) ) ), variable ) );
        Compare( "in a quote", () => Block( [variable], Assign( variable, value ), Invoke( Call( Quote( Lambda( variable ) ), Lambda( variable ).GetType().GetMethod( "Compile", Type.EmptyTypes )! ) ) ) );
        Compare( "in runtime variables", () => Block( [variable], Assign( variable, value ), Both( Call( Calls.Method( "ReadBoth" ), RuntimeVariables( variable ), Convert( Default( type ), typeof( object ) ) ), variable ) ) );
        Compare( "passed to a lambda", () => Invoke( Lambda( Both( variable, variable ), variable ), value ) );
        Compare( "passed by reference to a lambda", () =>
        {
            var place = Parameter( type.MakeByRefType(), "place" );
            return Block( [variable], Assign( variable, value ), Invoke( Lambda( typeof( ByReference<> ).MakeGenericType( type ), Assign( place, Default( type ) ), place ), variable ), variable );
        } );
        Compare( "equal to null", () => Equal( value, Constant( null, type ) ), exists: false );
        Compare( "null not equal to", () => NotEqual( Constant( null, type ), value ), exists: false );
        Compare( "same reference", () => ReferenceEqual( value, value ), exists: false );
        Compare( "new", () => New( type ), exists: false );
        Compare( "in an initializer", () => MemberInit( New( typeof( Holder<> ).MakeGenericType( type ) ), Bind( typeof( Holder<> ).MakeGenericType( type ).GetField( "Field" )!, value ), Bind( typeof( Holder<> ).MakeGenericType( type ).GetProperty( "Property" )!, value ) ) );
        Compare( "in a struct initializer", () => MemberInit( New( typeof( StructHolder<> ).MakeGenericType( type ) ), Bind( typeof( StructHolder<> ).MakeGenericType( type ).GetField( "Field" )!, value ), Bind( typeof( StructHolder<> ).MakeGenericType( type ).GetProperty( "Property" )!, value ) ) );

        foreach ( var method in new[] { "ToString", "GetHashCode", "GetType" }.Select( x => typeof( object ).GetMethod( x )! ) )
        {
            if ( method.Name != "GetHashCode" || type.IsValueType )
                Compare( method.Name, () => Call( value, method ) );
        }

        Compare( "Equals", () => Call( value, typeof( object ).GetMethod( "Equals", [typeof( object )] )!, Convert( value, typeof( object ) ) ) );

        if ( Nullable.GetUnderlyingType( type ) != null )
            Compare( "GetValueOrDefault", () => Call( value, type.GetMethod( "GetValueOrDefault", Type.EmptyTypes )! ) );

        // a switch, by the type's own equality and by each kind of method

        var samples = Samples.Of( type );

        foreach ( var comparison in new[] { null, "AreEqual", "AreEqualIn" } )
        foreach ( var trace in new[] { false, true } )
        {
            Expression Test( object? test ) => trace ? Trace.Of( Constant( test, type ) ) : Constant( test, type );

            Compare( $"switch by {comparison ?? "its operator"}{( trace ? ", traced" : "" )}", () => Switch(
                value,
                Constant( -1 ),
                comparison == null ? null : Calls.Method( comparison, type ),
                samples.Select( ( x, i ) => SwitchCase( Constant( i ), i > 1 ? [Test( x ), Test( samples[i - 1] )] : [Test( x )] ) ).Reverse().ToArray() ), exists: comparison != null );
        }
    } );

    [TestMethod]
    public void Arrays() => ForEachType( 500, ( comparer, type ) =>
    {
        var number = Parameter( type, "number" );
        var name = Samples.NameOf( type );

        // the largest arrays are left out: .NET may or may not have the memory

        var sizes = Inputs( type ).Where( x => IsSmall( x[0] ) ).ToArray();

        InContexts( comparer, $"array of a size in {name}", () => NewArrayBounds( typeof( int ), number ), [number], sizes );
        InContexts( comparer, $"table of sizes in {name}", () => NewArrayBounds( typeof( int ), number, Constant( 2 ) ), [number], sizes );
        InContexts( comparer, $"table of sizes with {name} last", () => NewArrayBounds( typeof( string ), Constant( 2 ), Trace.Of( number ) ), [number], sizes );
        InContexts( comparer, $"index in {name}", () => ArrayIndex( NewArrayInit( typeof( int ), Constant( 5 ), Constant( 6 ) ), number ), [number], Inputs( type ) );
        InContexts( comparer, $"place by {name}", () => ArrayAccess( NewArrayInit( typeof( int ), Constant( 5 ), Constant( 6 ) ), number ), [number], Inputs( type ) );

        // arrays of the type, with one, two and three dimensions and with other lower bounds

        foreach ( var (shape, lengths, bounds) in new (string, int[], int[])[] { ("one", [3], [0]), ("one from 1", [3], [1]), ("one from -2", [3], [-2]), ("two", [2, 3], [0, 0]), ("two from 1 and 5", [2, 3], [1, 5]), ("three", [1, 2, 2], [0, 0, 0]) } )
        {
            var arrayType = Array.CreateInstance( type, lengths, bounds ).GetType();
            var items = Variable( arrayType, "items" );
            var value = Parameter( type, "value" );
            var last = lengths.Zip( bounds, ( length, bound ) => Trace.Of( Constant( bound + length - 1 ) ) ).ToArray();

            Expression In( Func<Expression> body ) => Block( [items], Assign( items, Convert( Call( typeof( Array ).GetMethod( "CreateInstance", [typeof( Type ), typeof( int[] ), typeof( int[] )] )!, Constant( type, typeof( Type ) ), Constant( lengths ), Constant( bounds ) ), arrayType ) ), body() );

            void Compare( string what, Func<Expression> body ) => InContexts( comparer, $"{what} array of {name}, {shape}", () => In( body ), [value], Inputs( type ) );

            Compare( "write", () => Both( Assign( ArrayAccess( items, last ), value ), items ) );
            Compare( "read", () => Block( Assign( ArrayAccess( items, last ), value ), ArrayAccess( items, last ) ) );
            Compare( "read by index", () => Block( Assign( ArrayAccess( items, last ), value ), last.Length == 1 ? ArrayIndex( items, last[0] ) : ArrayIndex( items, last ) ) );
            Compare( "by reference", () => Block( Call( Calls.Method( "Set", type ), ArrayAccess( items, last ), value ), items ) );
            Compare( "add to", () => Block( Assign( ArrayAccess( items, last ), value ), Both( AddAssign( ArrayAccess( items, last ), value ), items ) ) );
            Compare( "outside", () => ArrayAccess( items, bounds.Select( x => Constant( x - 1 ) ) ) );
        }
    } );

    [TestMethod]
    public void OperatorMethods()
    {
        var comparer = new Comparer();
        var methods = typeof( OperatorCalls ).GetMethods( BindingFlags.Public | BindingFlags.Static | BindingFlags.DeclaredOnly );

        Parallel.ForEach( methods, method =>
        {
            var types = method.GetParameters().Select( x => x.ParameterType.IsByRef ? x.ParameterType.GetElementType()! : x.ParameterType ).ToArray();
            var operands = types.SelectMany( x => new[] { x, Nullable.GetUnderlyingType( x ) ?? ( x.IsValueType ? Samples.NullableOf( x ) : x ) } ).Distinct().ToArray();
            var results = operands.Append( method.ReturnType ).Append( typeof( object ) ).Append( typeof( int? ) ).Append( typeof( bool? ) ).Distinct().ToArray();

            foreach ( var left in operands )
            {
                var x = Parameter( left, "x" );

                foreach ( var kind in Operators )
                foreach ( var result in results )
                {
                    InContexts( comparer, $"{kind} {Samples.NameOf( left )} by {method} to {Samples.NameOf( result )}", () => MakeUnary( kind, x, result, method ), [x], Inputs( left ) );
                    comparer.Compare( $"{kind} {Samples.NameOf( left )} by {method} to {Samples.NameOf( result )}, then the variable", () => Lambda( Both( MakeUnary( kind, x, result, method ), x ), x ), Inputs( left ) );
                }

                if ( types.Length != 2 )
                    continue;

                foreach ( var right in operands )
                {
                    var y = Parameter( right, "y" );

                    foreach ( var kind in Operators )
                    foreach ( var lift in new[] { false, true } )
                    {
                        InContexts( comparer, $"{Samples.NameOf( left )} {kind} {Samples.NameOf( right )} by {method}, {lift}", () => MakeBinary( kind, x, y, lift, method ), [x, y], Inputs( left, right ) );
                        comparer.Compare( $"{Samples.NameOf( left )} {kind} {Samples.NameOf( right )} by {method}, {lift}, then the variables", () => Lambda( Both( MakeBinary( kind, x, y, lift, method ), x, y ), x, y ), Inputs( left, right ) );
                    }
                }
            }
        } );

        comparer.AssertNoDifference( atLeast: 2_000 );
    }

    /// <summary>Methods that an operator can be given, of each form that .NET takes.</summary>
    public static class OperatorCalls
    {
        public static int Add( int x, int y ) => x + y;
        public static int AddNullable( int? x, int? y ) => ( x ?? 100 ) + ( y ?? 1000 );
        public static int? AddToNullable( int x, int y ) => x == 1 ? null : x + y;
        public static int AddByReference( ref int x, ref int y ) => x++ + y++;
        public static int AddReadOnly( in int x, in int y ) => x + y;
        public static int? AddNullableByReference( ref int? x, ref int? y ) => x++ + y++;
        public static bool Less( int x, int y ) => x < y;
        public static bool? LessToNullable( int x, int y ) => x == 1 ? null : x < y;
        public static bool LessByReference( ref int x, ref int y ) => x++ < y++;
        public static object JoinToObject( int x, int y ) => $"{x},{y}";
        public static string Concat( string x, string y ) => $"{x},{y}";
        public static bool Longer( string x, string y ) => x?.Length > y?.Length;
        public static Money AddMoney( Money x, Money y ) => new( x.Value + y.Value );
        public static Money? AddMoneyToNullable( Money? x, Money? y ) => x ?? y;
        public static bool Both( bool x, bool y ) => x & y;
        public static int Negate( int x ) => -x;
        public static int NegateNullable( int? x ) => -x ?? 100;
        public static int? NegateToNullable( int x ) => x == 1 ? null : -x;
        public static int NegateByReference( ref int x ) => -x++;
        public static int NegateReadOnly( in int x ) => -x;
        public static bool IsOne( int x ) => x == 1;
        public static string Text( int x ) => $"{x}";
        public static object? Boxed( Money x ) => x.Value == 1 ? null : x;
        public static Counter Count( ref Counter x ) => new( x.Next() * 10 );
    }

    // Each kind of place that a value can be in. A place is worked out once, though it is read and written.

    private sealed record Place( string Name, ParameterExpression Variable, Expression Create, Func<Expression> Target );

    private static IEnumerable<Place> Places( Type type )
    {
        var holder = typeof( Holder<> ).MakeGenericType( type );
        var structHolder = typeof( StructHolder<> ).MakeGenericType( type );
        var list = typeof( List<> ).MakeGenericType( type );
        var nested = typeof( Holder<> ).MakeGenericType( structHolder );

        var variable = Variable( type, "variable" );
        yield return new Place( "a variable", variable, Default( type ), () => variable );

        var holders = Variable( holder, "holder" );
        yield return new Place( "a field", holders, New( holder ), () => Field( Trace.Of( holders ), "Field" ) );
        yield return new Place( "a property", holders, New( holder ), () => Property( Trace.Of( holders ), "Property" ) );
        yield return new Place( "a static property", holders, New( holder ), () => Property( null, holder, "Shared" ) );

        var structs = Variable( structHolder, "struct" );
        yield return new Place( "a field of a struct", structs, New( structHolder ), () => Field( structs, "Field" ) );
        yield return new Place( "a property of a struct", structs, New( structHolder ), () => Property( structs, "Property" ) );

        var nesteds = Variable( nested, "nested" );
        yield return new Place( "a field of a struct in a field", nesteds, New( nested ), () => Field( Field( Trace.Of( nesteds ), "Field" ), "Field" ) );

        var array = Variable( type.MakeArrayType(), "array" );
        yield return new Place( "an array element", array, NewArrayBounds( type, Constant( 2 ) ), () => ArrayAccess( Trace.Of( array ), Trace.Of( Constant( 1 ) ) ) );

        var table = Variable( type.MakeArrayType( 2 ), "table" );
        yield return new Place( "a table element", table, NewArrayBounds( type, Constant( 2 ), Constant( 2 ) ), () => ArrayAccess( table, Trace.Of( Constant( 1 ) ), Trace.Of( Constant( 0 ) ) ) );

        var structArray = Variable( structHolder.MakeArrayType(), "structs" );
        yield return new Place( "a field of a struct in an array", structArray, NewArrayBounds( structHolder, Constant( 2 ) ), () => Field( ArrayAccess( structArray, Trace.Of( Constant( 1 ) ) ), "Field" ) );

        var lists = Variable( list, "list" );
        yield return new Place( "a list item", lists, ListInit( New( list ), Default( type ) ), () => MakeIndex( Trace.Of( lists ), list.GetProperty( "Item" ), [Trace.Of( Constant( 0 ) )] ) );
    }

    private static void InContexts( Comparer comparer, string name, Func<Expression> make, ParameterExpression[] parameters, IReadOnlyList<object?[]> inputs, int count = int.MaxValue )
    {
        foreach ( var context in Contexts.Take( count ) )
            comparer.Compare( $"{name}, {context.Name}", () => Lambda( context.Make( make() ), parameters ), inputs );
    }

    private static Expression Both( params Expression[] values ) => NewArrayInit( typeof( object ), values.Select( x => Convert( x, typeof( object ) ) ) );

    private static IEnumerable<Type> Related( Type type )
    {
        var other = Nullable.GetUnderlyingType( type ) ?? ( type.IsValueType ? Samples.NullableOf( type ) : type );
        return new[] { type, other, typeof( int ), typeof( int? ), typeof( object ) }.Distinct();
    }

    private static bool IsSmall( object? size ) =>
        size is not ( null or string or char or DateTime ) and IConvertible number ? number.ToDouble( null ) is <= 1000 or > int.MaxValue : size is not char.MaxValue;

    private static object?[][] Inputs( Type type ) => Samples.Of( type ).Select( x => new[] { x } ).ToArray();
    private static object?[][] Inputs( Type first, Type second ) => ( from x in Samples.Of( first ) from y in Samples.Of( second ) select new[] { x, y } ).ToArray();

    private static void ForEachType( int atLeast, Action<Comparer, Type> compare )
    {
        var comparer = new Comparer();
        Parallel.ForEach( Samples.Types, type => compare( comparer, type ) );
        Console.WriteLine( $"{comparer.Compared} programs" );
        comparer.AssertNoDifference( atLeast );
    }

    private sealed class Replace( Expression from, Expression to ) : ExpressionVisitor
    {
        public override Expression? Visit( Expression? node ) => node == from ? to : base.Visit( node );
    }
}
