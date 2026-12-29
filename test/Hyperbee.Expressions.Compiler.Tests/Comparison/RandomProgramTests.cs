using System.Linq.Expressions;
using Hyperbee.Expressions.Compiler.Tests.TestSupport;
using static System.Linq.Expressions.Expression;

namespace Hyperbee.Expressions.Compiler.Tests.Comparison;

/// <summary>
/// Makes random programs and compares what they do with .NET's compiler. These find the bugs that need
/// several things at once, such as a jump out of a try while there are values on the stack.
/// </summary>
/// <remarks>
/// A number makes the same program every time, so a failure can be run again. To run other programs,
/// set COMPARISON_START to the first number, and COMPARISON_COUNT to how many to run.
/// </remarks>
[TestClass]
public class RandomProgramTests
{
    [TestMethod]
    public void Programs()
    {
        var start = Setting( "COMPARISON_START", 0 );
        var count = Setting( "COMPARISON_COUNT", 8_000 );

        var comparer = new Comparer();

        Parallel.For( start, start + count, seed =>
            comparer.Compare( $"program {seed}", () => new Generator( seed ).Create(), [[0, "a", null], [1, null, 2L], [-3, "", 5L]], exists: true ) );

        Console.WriteLine( $"{comparer.Compared} programs" );

        // .NET refuses some, as it can't jump out of an expression that has values waiting

        comparer.AssertNoDifference( atLeast: count / 2 );
    }

    [TestMethod]
    public void ProgramsWithATryInAFilter()
    {
        var start = Setting( "COMPARISON_START", 0 );
        var count = Setting( "COMPARISON_COUNT", 1_000 );

        var comparer = new Comparer();

        Parallel.For( start, start + count, seed =>
            comparer.Compare( $"program {seed}", () => new Generator( seed, hasTryInFilter: true ).Create(), [[0, "a", null], [1, null, 2L], [-3, "", 5L]], exists: true,
                forSystem: x => (LambdaExpression) new FilterMover().Visit( x ) ) );

        Console.WriteLine( $"{comparer.Compared} programs" );
        comparer.AssertNoDifference( atLeast: count / 2 );
    }

    private static int Setting( string name, int otherwise ) => int.TryParse( Environment.GetEnvironmentVariable( name ), out var value ) ? value : otherwise;

    private sealed class Generator( int seed, bool hasTryInFilter = false )
    {
        private static readonly Type[] Types =
        [
            typeof( int ), typeof( int ), typeof( long? ), typeof( string ), typeof( bool ), typeof( double ), typeof( short ), typeof( byte? ),
            typeof( bool? ), typeof( object ), typeof( Counter ), typeof( Normal ), typeof( decimal ), typeof( int[] )
        ];

        private static readonly Type[] Numbers = [typeof( int ), typeof( long? ), typeof( double ), typeof( short ), typeof( decimal ), typeof( byte? ), typeof( uint )];

        private readonly Random _random = new( seed );

        // The variables that can be used where the program is now, and the places it can jump to

        private readonly List<ParameterExpression> _variables = [];
        private readonly List<LabelTarget> _exits = [];

        private int _names;
        private bool _isQuoted;

        public LambdaExpression Create()
        {
            ParameterExpression[] parameters = [Parameter( typeof( int ), "a" ), Parameter( typeof( string ), "b" ), Parameter( typeof( long? ), "c" )];
            _variables.AddRange( parameters );

            var body = Declare( () =>
            {
                var values = new List<Expression> { Statement( 4 ), Statement( 4 ) };
                values.Add( NewArrayInit( typeof( object ), _variables.Append( Value( Any( Types ), 5 ) ).Select( x => Convert( x, typeof( object ) ) ) ) );
                return Block( values );
            } );

            return Lambda( body, parameters );
        }

        private T Any<T>( IReadOnlyList<T> items ) => items[_random.Next( items.Count )];

        private bool Chance( int count ) => _random.Next( count ) == 0;

        private string Name( string name ) => $"{name}{_names++}";

        // Declares variables for as long as the body is made. Each is assigned first, because .NET's
        // compiler leaves in it what was there before.

        private Expression Declare( Func<Expression> make )
        {
            var count = _variables.Count;
            var declared = Enumerable.Range( 0, 1 + _random.Next( 3 ) ).Select( _ => Variable( Any( Types ), Name( "v" ) ) ).ToArray();
            _variables.AddRange( declared );

            var body = make();

            _variables.RemoveRange( count, declared.Length );
            return Block( body.Type, declared, declared.Select( x => Assign( x, Sample( x.Type ) ) ).Append<Expression>( body ) );
        }

        private Expression Sample( Type type ) => Constant( Any( Samples.Types.Contains( type ) ? Samples.Of( type ) : [Activator.CreateInstance( type )] ), type );

        private Expression Leaf( Type type )
        {
            var known = _variables.Where( x => x.Type == type ).ToArray();
            return known.Length > 0 && !Chance( 3 ) ? Any( known ) : Chance( 5 ) ? Default( type ) : Sample( type );
        }

        private Expression Value( Type type, int depth )
        {
            if ( depth <= 0 )
                return Chance( 2 ) ? Trace.Of( Leaf( type ) ) : Leaf( type );

            depth--;

            switch ( _random.Next( 24 ) )
            {
                case 0:
                    return Trace.Of( Value( type, depth ) );
                case 1:
                    return Condition( Value( typeof( bool ), depth ), Value( type, depth ), Value( type, depth ) );
                case 2:
                    return Declare( () => Block( Statement( depth ), Value( type, depth ) ) );
                case 3:
                    return Block( Statement( depth ), Statement( depth ), Value( type, depth ) );
                case 4:
                    return TryFinally( Value( type, depth ), WithoutExits( () => Statement( depth ) ) );
                case 5:
                    return TryCatch( Value( type, depth ), Catch( Any( [typeof( Exception ), typeof( InvalidOperationException ), typeof( OverflowException )] ), Value( type, depth ) ) );
                case 6:
                    var error = Variable( typeof( Exception ), Name( "e" ) );
                    var filter = Trace.Of( Condition( Leaf( typeof( bool ) ), Leaf( typeof( bool ) ), Constant( true ) ) );

                    // .NET refuses this, and it is .NET that compiles a quoted lambda

                    if ( hasTryInFilter && !_isQuoted )
                        filter = WithoutExits( () => TryCatchFinally( Value( typeof( bool ), depth - 1 ), Trace.Of( Constant( 1 ) ), Catch( Variable( typeof( Exception ), Name( "e" ) ), filter ) ) );

                    return TryCatchFinally( Value( type, depth ), Trace.Of( Constant( 0 ) ), Catch( error, Block( Trace.Of( Property( Property( error, "Message" ), "Length" ) ), Value( type, depth ) ), filter ) );
                case 7:
                    return Exits( type, depth );
                case 8:
                    return Repeat( type, depth );
                case 9 when _exits.Count > 0:
                    var exit = Any( _exits );
                    return Condition( Value( typeof( bool ), depth ), Goto( exit, JumpValue( exit.Type, depth ), type ), Value( type, depth ) );
                case 10:
                    return Condition( Value( typeof( bool ), depth ), Throw( New( Any( [typeof( InvalidOperationException ), typeof( OverflowException )] ) ), type ), Value( type, depth ) );
                case 11:
                    var tested = Any( Types );
                    return Switch( Value( tested, depth ), Value( type, depth ), Calls.Method( Any( ["AreEqual", "AreEqualIn"] ), tested ),
                        SwitchCase( Value( type, depth ), Sample( tested ), Value( tested, 0 ) ), SwitchCase( Value( type, depth ), Value( tested, 1 ) ) );
                case 12:
                    return Switch( Value( typeof( int ), depth ), Value( type, depth ),
                        SwitchCase( Value( type, depth ), Constant( 0 ), Constant( 3 ) ), SwitchCase( Value( type, depth ), Constant( 1 ) ), SwitchCase( Value( type, depth ), Constant( 2 ), Constant( -1 ) ) );
                case 13:
                    var captured = WithoutExits( () => Lambda( Value( type, depth ) ) );
                    return Chance( 2 ) ? Invoke( captured ) : Invoke( Condition( Constant( true ), captured, Default( captured.Type ) ) );
                case 14:
                    var parameter = Parameter( Any( Types ), Name( "p" ) );
                    var argument = Value( parameter.Type, depth );
                    _variables.Add( parameter );
                    var invoked = WithoutExits( () => Lambda( Value( type, depth ), parameter ) );
                    _variables.Remove( parameter );
                    return Chance( 2 ) ? Invoke( invoked, argument ) : Invoke( Condition( Constant( true ), invoked, Default( invoked.Type ) ), argument );
                case 15 when Place( type, depth ) is { } place:
                    return Assign( place, Value( type, depth ) );
                case 16 when Place( type, depth ) is { } passed:
                    return Call( Calls.Method( "Set", type ), passed, Value( type, depth ) );
                case 17:
                    return Call( Calls.Method( "First", type ), Value( type, depth ), Value( type, depth ) );
                case 18 when !type.IsValueType || Nullable.GetUnderlyingType( type ) != null:
                    return Coalesce( Value( type, depth ), Value( type, depth ) );
                case 19:
                    return ArrayIndex( NewArrayInit( type, Value( type, depth ), Value( type, depth ) ), And( Value( typeof( int ), depth ), Constant( 1 ) ) );
                case 20:
                    var wasQuoted = _isQuoted;
                    _isQuoted = true;
                    var quoted = WithoutExits( () => Lambda( Value( type, 1 ) ) );
                    _isQuoted = wasQuoted;
                    return Invoke( Call( Quote( quoted ), quoted.GetType().GetMethod( "Compile", Type.EmptyTypes )! ) );
                default:
                    return Operator( type, depth );
            }
        }

        // What makes a value of one type from others

        private Expression Operator( Type type, int depth )
        {
            var plain = Nullable.GetUnderlyingType( type ) ?? type;
            var number = Any( Numbers );

            if ( type == typeof( bool ) )
            {
                return _random.Next( 9 ) switch
                {
                    0 => AndAlso( Value( type, depth ), Value( type, depth ) ),
                    1 => OrElse( Value( type, depth ), Value( type, depth ) ),
                    2 => Not( Value( type, depth ) ),
                    3 => LessThan( Value( number, depth ), Value( number, depth ) ),
                    4 => GreaterThanOrEqual( Value( number, depth ), Value( number, depth ) ),
                    5 => Equal( Value( number, depth ), Value( number, depth ) ),
                    6 => NotEqual( Value( typeof( string ), depth ), Value( typeof( string ), depth ) ),
                    7 => TypeIs( Value( typeof( object ), depth ), Any( Types ) ),
                    _ => Property( Value( typeof( long? ), depth ), "HasValue" )
                };
            }

            if ( type == typeof( bool? ) )
            {
                return _random.Next( 5 ) switch
                {
                    0 => AndAlso( Value( type, depth ), Value( type, depth ) ),
                    1 => OrElse( Value( type, depth ), Value( type, depth ) ),
                    2 => And( Value( type, depth ), Value( type, depth ) ),
                    3 => LessThan( Value( typeof( long? ), depth ), Value( typeof( long? ), depth ), true, null ),
                    _ => Convert( Value( typeof( bool ), depth ), type )
                };
            }

            if ( type == typeof( string ) )
                return Chance( 2 ) ? Call( Calls.Method( "Join" ), Value( typeof( int ), depth ), Value( typeof( object ), depth ), Value( type, depth ) ) : TypeAs( Value( typeof( object ), depth ), type );

            if ( type == typeof( object ) )
                return Convert( Value( Any( Types ), depth ), type );

            if ( type == typeof( int[] ) )
                return Chance( 3 ) ? NewArrayBounds( typeof( int ), And( Value( Any( [typeof( int ), typeof( long? )] ), depth ) is var size && size.Type == typeof( int ) ? size : Convert( Coalesce( size, Constant( 1L ) ), typeof( int ) ), Constant( 3 ) ) ) : NewArrayInit( typeof( int ), Value( typeof( int ), depth ), Value( typeof( int ), depth ) );

            if ( type == typeof( Counter ) )
                return New( typeof( Counter ).GetConstructors()[0], Value( typeof( int ), depth ) );

            if ( type == typeof( Normal ) )
                return Chance( 2 ) ? Convert( Value( typeof( int ), depth ), type ) : Or( Convert( Value( type, depth ), typeof( int ) ), Constant( 1 ) ) is var bits ? Convert( bits, type ) : null!;

            if ( type == typeof( int ) && Chance( 3 ) )
            {
                return _random.Next( 5 ) switch
                {
                    0 => ArrayLength( Value( typeof( int[] ), depth ) ),
                    1 when Place( typeof( Counter ), depth ) is { } counter => Call( counter, "Next", null ),
                    2 when Place( typeof( Counter ), depth ) is { } counter => AddAssign( Field( counter, "Value" ), Value( type, depth ) ),
                    3 => Convert( Value( typeof( Normal ), depth ), type ),
                    _ => Property( Value( typeof( string ), depth ), "Length" )
                };
            }

            // a byte has no arithmetic of its own

            if ( plain == typeof( byte ) )
                return Convert( Value( number, depth ), type );

            if ( Chance( 4 ) && Place( type, depth ) is { } place )
            {
                return _random.Next( 5 ) switch
                {
                    0 => PreIncrementAssign( place ),
                    1 => PostDecrementAssign( place ),
                    2 => MultiplyAssign( place, Value( type, depth ) ),
                    3 => SubtractAssignChecked( place, Value( type, depth ) ),
                    _ => AddAssign( place, Value( type, depth ) )
                };
            }

            return _random.Next( 9 ) switch
            {
                0 => Add( Value( type, depth ), Value( type, depth ) ),
                1 => Subtract( Value( type, depth ), Value( type, depth ) ),
                2 => Multiply( Value( type, depth ), Value( type, depth ) ),
                3 => Divide( Value( type, depth ), Value( type, depth ) ),
                4 => Modulo( Value( type, depth ), Value( type, depth ) ),
                5 => AddChecked( Value( type, depth ), Value( type, depth ) ),
                6 when type != typeof( uint ) => Negate( Value( type, depth ) ),
                7 => ConvertChecked( Value( number, depth ), type ),
                _ => Convert( Value( number, depth ), type )
            };
        }

        // What can be assigned

        private Expression? Place( Type type, int depth )
        {
            if ( Chance( 3 ) )
                return ArrayAccess( Trace.Of( NewArrayInit( type, Value( type, depth ), Leaf( type ) ) ), And( Value( typeof( int ), depth ), Constant( 1 ) ) );

            if ( type == typeof( int ) && _variables.Where( x => x.Type == typeof( Counter ) ).ToArray() is { Length: > 0 } counters && Chance( 3 ) )
                return Field( Any( counters ), "Value" );

            var known = _variables.Where( x => x.Type == type ).ToArray();
            return known.Length > 0 ? Any( known ) : null;
        }

        private Expression Statement( int depth )
        {
            depth--;

            // An if with nothing to do, before a try with a filter and a finally, crashes the .NET runtime
            // when .NET's compiler makes it: see EmptyJumpTests. So each if does something.

            return _random.Next( 6 ) switch
            {
                0 => IfThen( Value( typeof( bool ), depth ), Trace.Of( Value( Any( Types ), depth ) ) ),
                1 => IfThenElse( Value( typeof( bool ), depth ), Trace.Of( Value( Any( Types ), depth ) ), Trace.Of( Value( Any( Types ), depth ) ) ),
                2 => Block( typeof( void ), Value( Any( Types ), depth ), Value( Any( Types ), depth ) ),
                3 => Exits( typeof( void ), depth ),
                _ => Value( Any( Types ), depth )
            };
        }

        // A label that the expression before it can jump to

        private Expression Exits( Type type, int depth )
        {
            var exit = Label( type, Name( "exit" ) );

            _exits.Add( exit );
            var body = Block( Statement( depth ), Statement( depth ) );
            _exits.Remove( exit );

            // The outer block is for .NET's interpreter, which can't run a label directly in a case of a switch

            return Block( Block( type, body, Label( exit, JumpValue( type, depth ) ) ) );
        }

        // Where the target is void, a value is only run

        private Expression? JumpValue( Type type, int depth ) =>
            type != typeof( void ) ? Value( type, depth ) : Chance( 2 ) ? Value( Any( Types ), depth ) : null;

        // A loop that ends after a few passes, by its own count

        private Expression Repeat( Type type, int depth )
        {
            var count = Variable( typeof( int ), Name( "count" ) );
            var done = Label( type, Name( "done" ) );
            var next = Label( Name( "next" ) );
            var last = Value( type, depth );

            _exits.Add( next );
            _exits.Add( done );
            var body = Chance( 2 ) ? Statement( depth ) : Declare( () => Statement( depth ) );
            _exits.RemoveRange( _exits.Count - 2, 2 );

            return Block( [count], Assign( count, Constant( 0 ) ), Loop( Block( IfThen( GreaterThan( PreIncrementAssign( count ), Constant( 3 ) ), Break( done, last ) ), body ), done, next ) );
        }

        // A lambda, a finally and a filter can't jump out

        private T WithoutExits<T>( Func<T> make )
        {
            var exits = _exits.ToArray();
            _exits.Clear();

            var made = make();

            _exits.AddRange( exits );
            return made;
        }
    }
}
