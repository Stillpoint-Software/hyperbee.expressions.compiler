using System.Linq.Expressions;
using System.Reflection;
using System.Reflection.Emit;
using Hyperbee.Expressions.Compiler.Tests.TestSupport;
using static System.Linq.Expressions.Expression;

namespace Hyperbee.Expressions.Compiler.Tests.Expressions;

// A try, and a jump, both need an empty evaluation stack. These put each of them inside a
// larger expression that has already pushed something, and expect what .NET
// gives: the same result or exception, and the same side effects in the same order.
//
// The reference is the interpreter. The system compiler agrees with it everywhere but one
// place: it returns 11 for the 1 + 9 of "switch value" around "try in a catch".

[TestClass]
public class NonEmptyStackTests
{
    // --- The matrix: every enclosing expression around every inner one ---

    private static readonly LabelTarget Exit = Label( typeof( string ), "exit" );

    // Each takes an int expression and gives a larger expression that evaluates it with
    // something already on the stack.

    private static readonly Dictionary<string, Func<Expression, Expression>> Outer = new()
    {
        ["add"] = x => Add( Log( 1 ), x ),
        ["add, more after"] = x => Add( Add( Log( 1 ), x ), Add( Log( 2 ), Log( 3 ) ) ),
        ["compare"] = x => LessThan( Log( 1 ), x ),
        ["static call"] = x => Call( typeof( Target ), nameof( Target.Three ), null, Log( 1 ), x, Log( 2 ) ),
        ["instance call"] = x => Call( NewTarget(), nameof( Target.Plus ), null, x ),
        ["struct instance call"] = x => Call( New( typeof( Point ).GetConstructor( [typeof( int ), typeof( int )] )!, Log( 1 ), x ), nameof( Point.Sum ), null ),
        ["constructor"] = x => Field( New( typeof( Point ).GetConstructor( [typeof( int ), typeof( int )] )!, Log( 1 ), x ), nameof( Point.Y ) ),
        ["member init"] = x => Field( MemberInit( New( typeof( Target ) ), Bind( typeof( Target ).GetField( nameof( Target.Value ) )!, x ) ), nameof( Target.Value ) ),
        ["list init"] = x => Property( ListInit( New( typeof( List<int> ) ), Log( 1 ), x ), "Item", Constant( 1 ) ),
        ["array init"] = x => ArrayIndex( NewArrayInit( typeof( int ), Log( 1 ), x, Log( 2 ) ), Constant( 1 ) ),
        ["array index"] = x => ArrayIndex( Constant( Enumerable.Range( 0, 200 ).ToArray() ), x ),
        ["array assign"] = x => Assign( ArrayAccess( Constant( new int[4] ), Constant( 1 ) ), x ),
        ["field assign"] = x => Assign( Field( NewTarget(), nameof( Target.Value ) ), x ),
        ["property assign"] = x => Assign( Property( NewTarget(), nameof( Target.Property ) ), x ),
        ["string concat"] = x => Add( Constant( "a" ), Call( x, nameof( ToString ), null ), typeof( string ).GetMethod( nameof( string.Concat ), [typeof( string ), typeof( string )] ) ),
        ["conditional arm"] = x => Add( Log( 1 ), Condition( Equal( Log( 2 ), Constant( 2 ) ), x, Constant( 0 ) ) ),
        ["conditional test"] = x => Add( Log( 1 ), Condition( GreaterThan( x, Constant( 0 ) ), Constant( 5 ), Constant( 6 ) ) ),
        ["switch value"] = x => Add( Log( 1 ), Switch( x, Constant( 9 ), SwitchCase( Constant( 8 ), Constant( 7 ) ) ) ),
        ["switch arm"] = x => Add( Log( 1 ), Switch( Log( 2 ), x, SwitchCase( Constant( 8 ), Constant( 7 ) ) ) ),
        ["switch test"] = x => Switch( Log( 7 ), Constant( 9 ), SwitchCase( Constant( 8 ), x ) ),
        ["and also"] = x => AndAlso( Equal( Log( 1 ), Constant( 1 ) ), GreaterThan( x, Constant( 0 ) ) ),
        ["coalesce"] = x => Coalesce( Constant( null, typeof( string ) ), Call( Log( 1 ), nameof( ToString ), null ) ) is var c ? Add( Property( c, "Length" ), x ) : null!,
        ["lambda argument"] = x => Invoke( Constant( (Func<int, int, int>) ( ( a, b ) => a * 100 + b ) ), Log( 1 ), x ),
        ["convert"] = x => Add( Convert( Log( 1 ), typeof( long ) ), Convert( x, typeof( long ) ) ),
        ["nullable"] = x => Add( Convert( Log( 1 ), typeof( int? ) ), Convert( x, typeof( int? ) ) ),
        ["nested in a try"] = x => Add( Log( 1 ), TryFinally( Add( Log( 2 ), x ), Log( 3 ) ) ),
        ["after code that never runs"] = x => Add( Log( 1 ), Add( SameCaseTwice( Constant( 8 ) ), x ) ),
        ["statement"] = x => x
    };

    private static readonly Dictionary<string, Func<Expression>> Inner = new()
    {
        ["try, no throw"] = () => TryCatch( Log( 7 ), Catch( typeof( Exception ), Log( 8 ) ) ),
        ["try, caught"] = () => TryCatch( Fail( 7 ), Catch( typeof( InvalidOperationException ), Log( 8 ) ) ),
        ["try, not caught"] = () => TryCatch( Fail( 7 ), Catch( typeof( FormatException ), Log( 8 ) ) ),
        ["try, caught variable"] = () =>
        {
            var e = Parameter( typeof( Exception ), "e" );
            return TryCatch( Fail( 7 ), Catch( e, Property( Property( e, "Message" ), "Length" ) ) );
        },
        ["try, filter"] = () => TryCatch( Fail( 7 ),
            Catch( typeof( InvalidOperationException ), Log( 8 ), Constant( false ) ),
            Catch( typeof( InvalidOperationException ), Log( 9 ), Constant( true ) ) ),
        ["try, finally"] = () => TryFinally( Log( 7 ), Log( 8 ) ),
        ["try, catch and finally"] = () => TryCatchFinally( Fail( 7 ), Log( 8 ), Catch( typeof( Exception ), Log( 9 ) ) ),
        ["try, finally and throw"] = () => TryFinally( Fail( 7 ), Log( 8 ) ),
        ["try in a try"] = () => TryCatch( Add( Log( 1 ), TryCatch( Fail( 2 ), Catch( typeof( FormatException ), Log( 3 ) ) ) ), Catch( typeof( Exception ), Log( 4 ) ) ),
        ["try in a catch"] = () => TryCatch( Fail( 1 ), Catch( typeof( Exception ), Add( Log( 2 ), TryCatch( Fail( 3 ), Catch( typeof( Exception ), Log( 4 ) ) ) ) ) ),
        ["void try in a block"] = () => Block( TryCatch( Block( typeof( void ), Fail( 1 ) ), Catch( typeof( Exception ), Block( typeof( void ), Log( 2 ) ) ) ), Log( 3 ) ),
        ["return"] = () => Block( Return( Exit, Constant( "left" ) ), Log( 7 ) ),
        ["return, typed"] = () => Return( Exit, Constant( "left" ), typeof( int ) ),
        ["return, not taken"] = () => Block( IfThen( Equal( Log( 1 ), Constant( 2 ) ), Return( Exit, Constant( "left" ) ) ), Log( 7 ) ),
        ["return, taken"] = () => Block( IfThen( Equal( Log( 1 ), Constant( 1 ) ), Return( Exit, Constant( "left" ) ) ), Log( 7 ) ),
        ["return from a try"] = () => TryFinally( Block( Return( Exit, Constant( "left" ) ), Log( 7 ) ), Log( 8 ) ),
        ["return from a catch"] = () => TryCatch( Fail( 7 ), Catch( typeof( Exception ), Block( Return( Exit, Constant( "left" ) ), Log( 8 ) ) ) ),
        ["return inside an argument"] = () => Add( Log( 5 ), Block( Return( Exit, Constant( "left" ) ), Log( 7 ) ) ),
        ["return its own value"] = () =>
        {
            var own = Label( typeof( int ), "own" );
            return Label( own, Block( IfThen( Equal( Log( 1 ), Constant( 1 ) ), Return( own, Log( 5 ) ) ), Log( 7 ) ) );
        },
        ["throw"] = () => Throw( New( typeof( FormatException ) ), typeof( int ) ),
        ["throw, not taken"] = () => Condition( Equal( Log( 1 ), Constant( 1 ) ), Log( 7 ), Throw( New( typeof( FormatException ) ), typeof( int ) ) ),
        ["loop"] = () =>
        {
            var i = Variable( typeof( int ), "i" );
            var done = Label( typeof( int ), "done" );
            var next = Label( "next" );

            return Block( [i], Assign( i, Constant( 0 ) ), Loop( Block(
                PreIncrementAssign( i ),
                IfThen( Equal( i, Constant( 2 ) ), Continue( next ) ),
                Add( i, Log( i ) ),
                IfThen( GreaterThan( i, Constant( 3 ) ), Break( done, i ) ) ), done, next ) );
        },
        ["loop with a try"] = () =>
        {
            var i = Variable( typeof( int ), "i" );
            var done = Label( typeof( int ), "done" );
            var next = Label( "next" );

            return Block( [i], Assign( i, Constant( 0 ) ), Loop( Block(
                PreIncrementAssign( i ),
                TryCatchFinally(
                    Block( typeof( void ),
                        IfThen( Equal( i, Constant( 2 ) ), Continue( next ) ),
                        IfThen( GreaterThan( i, Constant( 4 ) ), Break( done, i ) ),
                        IfThen( Equal( i, Constant( 3 ) ), Block( typeof( void ), Fail( 30 ) ) ) ),
                    Log( i ),
                    Catch( typeof( InvalidOperationException ), Block( typeof( void ), Log( 31 ) ) ) ) ), done, next ) );
        },
        ["goto back"] = () =>
        {
            var i = Variable( typeof( int ), "i" );
            var top = Label( "top" );

            return Block( [i], Assign( i, Constant( 0 ) ), Label( top ), PreIncrementAssign( i ), IfThen( LessThan( i, Log( 3 ) ), Goto( top ) ), i );
        },
        ["goto forward"] = () =>
        {
            var end = Label( "end" );
            return Block( Goto( end ), Log( 1 ), Label( end ), Log( 7 ) );
        },
        ["switch that returns"] = () => Switch( Log( 2 ), Log( 9 ),
            SwitchCase( Log( 5 ), Constant( 1 ) ),
            SwitchCase( Block( Return( Exit, Constant( "left" ) ), Log( 6 ) ), Constant( 2 ) ) )
    };

    public static IEnumerable<object[]> Matrix()
        => from outer in Outer.Keys from inner in Inner.Keys select new object[] { outer, inner };

    [TestMethod]
    [DynamicData( nameof( Matrix ) )]
    public void Matrix_ShouldMatchTheInterpreter( string outer, string inner )
    {
        AssertSame( Body() );
        return;

        // The enclosing expression's value as text, or what a return gives instead

        Expression Body()
        {
            var value = Variable( typeof( object ), "value" );

            return Label( Exit, Block( [value],
                Assign( value, Convert( Outer[outer]( Inner[inner]() ), typeof( object ) ) ),
                Call( typeof( Target ), nameof( Target.Text ), null, value ) ) );
        }
    }

    // --- Every type of value that can be waiting on the stack ---

    public static IEnumerable<object[]> Values() =>
    [
        [true], [(byte) 200], [(sbyte) -5], [(short) -300], [(ushort) 60000], ['x'], [-7], [4000000000u], [-5000000000L], [ulong.MaxValue],
        [1.25f], [2.5], ["text"], [12.50m], [DayOfWeek.Friday], [LongEnum.Big], [ByteEnum.Top], [Guid.Empty], [new DateTime( 2026, 12, 22 )],
        [new[] { 1, 2 }], [new Point( 3, 4 )], [typeof( string )], [new Hidden()]
    ];

    [TestMethod]
    [DynamicData( nameof( Values ) )]
    public void WaitingValue_ShouldKeepItsTypeAndValue( object value )
    {
        var join = typeof( Target ).GetMethod( nameof( Target.Join ) )!.MakeGenericMethod( value.GetType() );
        var holder = Constant( Activator.CreateInstance( typeof( Holder<> ).MakeGenericType( value.GetType() ), value ) );

        AssertSame( Call( join, Constant( value, value.GetType() ), Thrower( Constant( value, value.GetType() ) ) ) );
        AssertSame( Call( join, Field( holder, "Value" ), Thrower( Field( holder, "Value" ) ) ) );
        AssertSame( Call( join, ArrayIndex( NewArrayInit( value.GetType(), Field( holder, "Value" ) ), Constant( 0 ) ), Thrower( Field( holder, "Value" ) ) ) );
        AssertSame( Call( join, Convert( Convert( Field( holder, "Value" ), typeof( object ) ), value.GetType() ), Thrower( Field( holder, "Value" ) ) ) );

        static Expression Thrower( Expression result ) => TryCatch( Block( Fail( 1 ), result ), Catch( typeof( Exception ), result ) );
    }

    [TestMethod]
    [DataRow( null )]
    [DataRow( 5 )]
    public void WaitingNullable_ShouldKeepItsValue( int? value )
    {
        var join = typeof( Target ).GetMethod( nameof( Target.Join ) )!.MakeGenericMethod( typeof( int? ) );
        AssertSame( Call( join, Constant( value, typeof( int? ) ), Convert( Inner["try, caught"](), typeof( int? ) ) ) );
    }

    [TestMethod]
    public void WaitingNull_ShouldStayNull()
        => AssertSame( Call( typeof( Target ), nameof( Target.JoinText ), null, Constant( null, typeof( string ) ), Call( Inner["try, caught"](), nameof( ToString ), null ) ) );

    [TestMethod]
    [DataRow( true )]
    [DataRow( false )]
    public void WaitingConditional_WithArmsOfDifferentTypes_ShouldKeepItsValue( bool first )
    {
        var arms = Condition( Equal( Log( first ? 1 : 0 ), Constant( 1 ) ), Constant( "text" ), Constant( new Version( 1, 2 ) ), typeof( object ) );
        AssertSame( Call( typeof( Target ), nameof( Target.JoinText ), null, arms, Convert( Inner["try, caught"](), typeof( object ) ) ) );
    }

    [TestMethod]
    [DataRow( ExpressionType.Add )]
    [DataRow( ExpressionType.AddChecked )]
    [DataRow( ExpressionType.Subtract )]
    [DataRow( ExpressionType.SubtractChecked )]
    [DataRow( ExpressionType.Multiply )]
    [DataRow( ExpressionType.MultiplyChecked )]
    [DataRow( ExpressionType.Divide )]
    [DataRow( ExpressionType.Modulo )]
    [DataRow( ExpressionType.And )]
    [DataRow( ExpressionType.Or )]
    [DataRow( ExpressionType.ExclusiveOr )]
    [DataRow( ExpressionType.LeftShift )]
    [DataRow( ExpressionType.RightShift )]
    [DataRow( ExpressionType.Equal )]
    [DataRow( ExpressionType.LessThan )]
    [DataRow( ExpressionType.GreaterThanOrEqual )]
    public void WaitingOperatorResult_ShouldKeepItsValue( ExpressionType op )
    {
        foreach ( var type in new[] { typeof( int ), typeof( uint ), typeof( long ), typeof( ulong ), typeof( short ) } )
        {
            var right = op is ExpressionType.LeftShift or ExpressionType.RightShift ? typeof( int ) : type;
            var waiting = MakeBinary( op, Convert( Log( 29 ), type ), Convert( Log( 3 ), right ) );
            var join = typeof( Target ).GetMethod( nameof( Target.Join ) )!.MakeGenericMethod( waiting.Type );

            AssertSame( Call( join, waiting, Block( TryCatch( Fail( 1 ), Catch( typeof( Exception ), Log( 2 ) ) ), waiting ) ) );
        }
    }

    [TestMethod]
    public void WaitingUnaryResult_ShouldKeepItsValue()
    {
        Expression[] waiting =
        [
            Negate( Log( 5 ) ), Not( Log( 5 ) ), Not( Equal( Log( 5 ), Constant( 5 ) ) ), TypeIs( Constant( "a", typeof( object ) ), typeof( string ) ),
            Property( TypeAs( Constant( "abc", typeof( object ) ), typeof( string ) ), "Length" ), ArrayLength( Constant( new int[3] ) ),
            Unbox( Constant( 6, typeof( object ) ), typeof( int ) ), Property( null, typeof( Target ), nameof( Target.StaticProperty ) ),
            Field( null, typeof( Target ), nameof( Target.StaticField ) ), Default( typeof( int ) ), ConvertChecked( Constant( 5L ), typeof( int ) ),
            Property( NewArrayBounds( typeof( string ), Constant( 4 ) ), "Length" )
        ];

        foreach ( var value in waiting )
        {
            var join = typeof( Target ).GetMethod( nameof( Target.Join ) )!.MakeGenericMethod( value.Type );
            AssertSame( Call( join, value, Block( Inner["try, caught"](), value ) ) );
        }
    }

    // --- Values the system compiler refuses to move ---

    [TestMethod]
    public void WaitingReference_ShouldStillReachTheVariable()
    {
        // The address of x is waiting while the try runs, so the call has to write to x itself

        var x = Variable( typeof( int ), "x" );
        var body = Block( [x],
            Assign( x, Constant( 5 ) ),
            Call( typeof( Target ), nameof( Target.AddTo ), null, x, Inner["try, caught"]() ),
            x );

        Assert.AreEqual( 13, HyperbeeCompiler.Compile( Lambda<Func<int>>( body ) )() );
    }

    [TestMethod]
    public void WaitingStructReference_ShouldStillReachTheVariable()
    {
        var p = Variable( typeof( Point ), "p" );
        var body = Block( [p],
            Assign( p, Constant( new Point( 1, 2 ) ) ),
            Assign( Field( p, nameof( Point.X ) ), Inner["try, caught"]() ),
            Field( p, nameof( Point.X ) ) );

        Assert.AreEqual( 8, HyperbeeCompiler.Compile( Lambda<Func<int>>( body ) )() );
    }

    private delegate int RefFunc( ref int value );

    [TestMethod]
    public void WaitingRefParameter_ShouldStillReachTheCaller()
    {
        var x = Parameter( typeof( int ).MakeByRefType(), "x" );
        var body = Block( Call( typeof( Target ), nameof( Target.AddTo ), null, x, Inner["try, caught"]() ), Constant( 1 ) );

        var value = 5;
        HyperbeeCompiler.Compile( Lambda<RefFunc>( body, x ) )( ref value );

        Assert.AreEqual( 13, value );
    }

    // --- Arguments, closures and other ways of compiling ---

    [TestMethod]
    [DataRow( 1, 13 )]
    [DataRow( 0, -1 )]
    public void WaitingParameter_ShouldKeepItsValue( int divisor, int expected )
    {
        var a = Parameter( typeof( int ), "a" );
        var b = Parameter( typeof( int ), "b" );
        var safe = TryCatch( Divide( Constant( 3 ), b ), Catch( typeof( DivideByZeroException ), Constant( -11 ) ) );
        var lambda = Lambda<Func<int, int, int>>( Add( a, safe ), a, b );

        Assert.AreEqual( expected, lambda.Compile()( 10, divisor ) );
        Assert.AreEqual( expected, HyperbeeCompiler.Compile( lambda )( 10, divisor ) );
    }

    [TestMethod]
    public void CapturedVariable_AssignedFromATry_ShouldBeSeenByTheLambda()
    {
        var x = Variable( typeof( int ), "x" );
        var read = Variable( typeof( Func<int> ), "read" );

        AssertSame( Block( [x, read],
            Assign( read, Lambda<Func<int>>( Add( x, Constant( 1 ) ) ) ),
            Assign( x, Inner["try, caught"]() ),
            Call( Add( Invoke( read ), Inner["loop"]() ), nameof( ToString ), null ) ) );
    }

    // --- Values that wait while code that never runs is passed ---

    // What each arm of a switch or conditional leaves on the stack has to agree, and an arm that
    // nothing jumps to has no say in it

    private static readonly Dictionary<string, Func<Expression>> NeverRuns = new()
    {
        ["case with the constant of an earlier one"] = () => SameCaseTwice( Constant( 8 ) ),
        ["the same, with no default to reach"] = () => Switch( Log( 1 ), Constant( 9 ),
            SwitchCase( Constant( 7 ), Constant( 1 ), Constant( 2 ) ), SwitchCase( Constant( 8 ), Constant( 2 ), Constant( 1 ) ) ),
        ["the same, first in the switch"] = () => Switch( Log( 3 ), Constant( 9 ),
            SwitchCase( Constant( 7 ), Constant( 1 ), Constant( 2 ) ), SwitchCase( Constant( 8 ), Constant( 1 ) ), SwitchCase( Constant( 6 ), Constant( 3 ) ) ),
        ["case with a try"] = () => SameCaseTwice( Inner["try, caught"]() ),
        ["case with a try and finally"] = () => SameCaseTwice( Inner["try, catch and finally"]() ),
        ["case with a loop"] = () => SameCaseTwice( Inner["loop"]() ),
        ["case with a loop and a try"] = () => SameCaseTwice( Inner["loop with a try"]() ),
        ["case with a jump back"] = () => SameCaseTwice( Inner["goto back"]() ),
        ["case that returns"] = () => SameCaseTwice( Inner["return"]() ),
        ["case with the same again"] = () => SameCaseTwice( SameCaseTwice( Constant( 6 ) ) ),
        ["arms of a test that throws"] = () => Condition( Equal( Log( 1 ), Constant( 1 ) ), Log( 7 ),
            Condition( Throw( New( typeof( FormatException ) ), typeof( bool ) ), Log( 8 ), Log( 9 ) ) ),
        ["cases of a value that throws"] = () => Condition( Equal( Log( 1 ), Constant( 1 ) ), Log( 7 ),
            Switch( Throw( New( typeof( FormatException ) ), typeof( int ) ), Log( 8 ), SwitchCase( Log( 9 ), Constant( 1 ), Constant( 2 ) ) ) )
    };

    public static IEnumerable<object[]> NeverRunsData()
        => from dead in NeverRuns.Keys from inner in new[] { "try, caught", "return, not taken", "loop with a try" } select new object[] { dead, inner };

    [TestMethod]
    [DynamicData( nameof( NeverRunsData ) )]
    public void WaitingValue_ShouldPassCodeThatNeverRuns( string dead, string inner )
        => AssertSame( Label( Exit, NeverRunsBefore( dead, inner ) ) );

    [TestMethod]
    [DynamicData( nameof( NeverRunsData ) )]
    public void WaitingValue_ShouldPassCodeThatNeverRuns_InASavedFile( string dead, string inner )
    {
        var body = Label( Exit, NeverRunsBefore( dead, inner ) );

        Target.Reset();
        var expected = Lambda<Func<string>>( body ).Compile( preferInterpretation: true )() + Target.Logged;

        var assembly = new PersistedAssemblyBuilder( new AssemblyName( "Saved" ), typeof( object ).Assembly );
        var type = assembly.DefineDynamicModule( "Saved" ).DefineType( "T", TypeAttributes.Public );
        HyperbeeCompiler.CompileToMethod( Lambda<Func<string>>( body ), type.DefineMethod( "Run", MethodAttributes.Public | MethodAttributes.Static, typeof( string ), Type.EmptyTypes ) );
        type.CreateType();

        using var file = new MemoryStream();
        assembly.Save( file );
        file.Position = 0;

        Target.Reset();
        var saved = new System.Runtime.Loader.AssemblyLoadContext( "Saved" ).LoadFromStream( file ).GetType( "T" )!;

        Assert.AreEqual( expected, saved.GetMethod( "Run" )!.Invoke( null, null ) + Target.Logged );
    }

    private static Expression NeverRunsBefore( string dead, string inner )
        => Call( Call( typeof( Target ), nameof( Target.Three ), null, Log( 4 ), NeverRuns[dead](), Inner[inner]() ), nameof( ToString ), null );

    // The second case can't be reached, because the first one takes both of the values

    private static Expression SameCaseTwice( Expression body ) => Switch( Log( 1 ), Constant( 9 ),
        SwitchCase( Constant( 7 ), Constant( 1 ), Constant( 2 ) ),
        SwitchCase( body, Constant( 1 ) ) );

    [TestMethod]
    [DataRow( "try, caught", 9 )]
    [DataRow( "loop with a try", 6 )]
    [DataRow( "return its own value", 6 )]
    public void CompileToMethod_ShouldMoveWaitingValues( string inner, int expected )
    {
        Target.Reset();

        var type = AssemblyBuilder.DefineDynamicAssembly( new AssemblyName( "NonEmptyStack" ), AssemblyBuilderAccess.Run )
            .DefineDynamicModule( "m" ).DefineType( "T", TypeAttributes.Public );
        var method = type.DefineMethod( "Run", MethodAttributes.Public | MethodAttributes.Static, typeof( int ), Type.EmptyTypes );

        HyperbeeCompiler.CompileToMethod( Lambda<Func<int>>( Add( Constant( 1 ), Inner[inner]() ) ), method );

        Assert.AreEqual( expected, type.CreateType().GetMethod( "Run" )!.Invoke( null, null ) );
    }

    [TestMethod]
    public void StatementPosition_ShouldNotAddTemporaries()
    {
        // The common shapes push nothing first, so they must compile to what they did before

        var i = Variable( typeof( int ), "i" );
        var done = Label( "done" );
        var body = Block( [i],
            Loop( TryCatch( Block( typeof( void ), IfThen( GreaterThan( i, Constant( 3 ) ), Break( done ) ), PreIncrementAssign( i ) ),
                Catch( typeof( Exception ), Empty() ) ), done ),
            Constant( 1 ) );

        var ir = new Compiler.IR.IRBuilder();
        new Compiler.Lowering.ExpressionLowerer( ir ).Lower( Lambda<Func<int>>( body ), 0 );
        var before = ir.Locals.Count;
        Compiler.Passes.StackSpillPass.Run( ir );

        Assert.AreEqual( before, ir.Locals.Count );
    }

    // --- Support ---

    private static void AssertSame( Expression body )
    {
        var lambda = Lambda<Func<string>>( body );

        var expected = Run( lambda.Compile( preferInterpretation: true ) );

        Assert.AreEqual( expected, Run( HyperbeeCompiler.Compile( lambda ) ) );
        return;

        static string Run( Func<string> compiled )
        {
            Target.Reset();

            string result;
            try
            {
                result = compiled();
            }
            catch ( Exception ex ) when ( ex is InvalidOperationException or FormatException )
            {
                result = ex.GetType().Name + ": " + ex.Message;
            }

            return result + " | " + Target.Logged;
        }
    }

    private static Expression NewTarget() => New( typeof( Target ) );
    private static Expression Log( int value ) => Log( Constant( value ) );
    private static Expression Log( Expression value ) => Call( typeof( Target ), nameof( Target.Log ), null, value );
    private static Expression Fail( int value ) => Call( typeof( Target ), nameof( Target.Fail ), null, Constant( value ) );

    public class Target
    {
        [ThreadStatic] private static List<int>? _log;

        public static int StaticField = 3;
        public static int StaticProperty => 4;

        public int Value = 1;
        public int Property { get; set; }

        public static string Logged => string.Join( ",", _log! );
        public static void Reset() => _log = [];

        public static int Log( int value )
        {
            _log!.Add( value );
            return value;
        }

        public static int Fail( int value )
        {
            _log!.Add( -value );
            throw new InvalidOperationException( "fail " + value );
        }

        public static int Three( int a, int b, int c ) => a * 10000 + b * 100 + c;
        public static void AddTo( ref int target, int value ) => target += value;
        public static string Join<T>( T a, T b ) => Text( a ) + "/" + Text( b );
        public static string JoinText( object a, object b ) => Text( a ) + "/" + Text( b );
        public static string Text( object? value ) => FormattableString.Invariant( $"{value ?? "null"}:{value?.GetType().Name}" );

        public int Plus( int value ) => Value * 100 + value;
    }

    public struct Point( int x, int y )
    {
        public int X = x;
        public int Y = y;

        public readonly int Sum() => X * 100 + Y;
        public override readonly string ToString() => $"{X},{Y}";
    }

    public class Holder<T>( T value )
    {
        public T Value = value;
    }

    private sealed class Hidden
    {
        public override string ToString() => "hidden";
    }

    public enum LongEnum : long { Big = 1L << 40 }
    public enum ByteEnum : byte { Top = 255 }
}
