using System.Collections;
using System.Linq.Expressions;
using System.Reflection;
using System.Reflection.Emit;
using Hyperbee.Expressions.Compiler.Tests.TestSupport;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using static System.Linq.Expressions.Expression;

namespace Hyperbee.Expressions.Compiler.Tests.Expressions;

// A change to a value type has to reach the place that holds it, not a copy. Each case gives
// its result and the state it leaves behind, and Compile() gives the answer to match.

[TestClass]
[DoNotParallelize] // the cases share static fields
public class ChangeInPlaceTests
{
    private static readonly ParameterExpression H = Parameter( typeof( Holder ), "h" );
    private static readonly ParameterExpression LocalP = Variable( typeof( P ), "p" );
    private static readonly ParameterExpression LocalO = Variable( typeof( O ), "o" );
    private static readonly ParameterExpression LocalI = Variable( typeof( int ), "i" );
    private static readonly MethodInfo Ref = typeof( Holder ).GetMethod( "Ref" )!;
    private static readonly FieldInfo V = typeof( P ).GetField( "V" )!;

    private static readonly Dictionary<string, Func<Expression>> Places = new()
    {
        ["array"] = () => ArrayAccess( Field( H, "Items" ), Constant( 0 ) ),
        ["arrayindex"] = () => ArrayIndex( Field( H, "Items" ), Constant( 0 ) ),
        ["array2d"] = () => ArrayAccess( Field( H, "Grid" ), Constant( 0 ), Constant( 1 ) ),
        ["field"] = () => Field( H, "One" ),
        ["nested"] = () => Field( Field( H, "Out" ), "In" ),
        ["nestedarray"] = () => Field( ArrayAccess( Field( H, "Outs" ), Constant( 0 ) ), "In" ),
        ["static"] = () => Field( null, typeof( Holder ), "S" ),
        ["readonly"] = () => Field( H, "Ro" ),
        ["prop"] = () => Property( H, "Prop" ),
        ["list"] = () => Property( Field( H, "List" ), "Item", Constant( 0 ) ),
        ["unbox"] = () => Unbox( Field( H, "Boxed" ), typeof( P ) )
    };

    private static readonly Dictionary<string, Func<Expression, Expression>> Changes = new()
    {
        ["assign"] = p => Assign( Field( p, "V" ), Constant( 5 ) ),
        ["add"] = p => AddAssign( Field( p, "V" ), Constant( 5 ) ),
        ["preinc"] = p => PreIncrementAssign( Field( p, "V" ) ),
        ["postinc"] = p => PostIncrementAssign( Field( p, "V" ) ),
        ["propset"] = p => Assign( Property( p, "Q" ), Constant( 5 ) ),
        ["propadd"] = p => AddAssign( Property( p, "Q" ), Constant( 5 ) ),
        ["indexer"] = p => Assign( Property( p, "Item", Constant( 1 ) ), Constant( 5 ) ),
        ["call"] = p => Call( p, "Bump", null ),
        ["ref"] = p => Call( typeof( Holder ), "Ref", null, Field( p, "V" ) ),
        ["refwhole"] = p => Call( typeof( Holder ), "RefP", null, p ),
        ["iface"] = p => Call( p, "ToString", null ),
        ["refprop"] = p => Call( typeof( Holder ), "Ref", null, Property( p, "Q" ) )
    };

    private static readonly Dictionary<string, Func<Expression>> Cases = new()
    {
        ["local/assign"] = () => Block( [LocalP], Assign( Field( LocalP, "V" ), Constant( 5 ) ), Field( LocalP, "V" ) ),
        ["local/add"] = () => Block( [LocalP], AddAssign( Field( LocalP, "V" ), Constant( 5 ) ), Field( LocalP, "V" ) ),
        ["local/nested"] = () => Block( [LocalO], Assign( Field( Field( LocalO, "In" ), "V" ), Constant( 5 ) ), Field( Field( LocalO, "In" ), "V" ) ),
        ["captured/assign"] = () => Block( [LocalP], Assign( Field( LocalP, "V" ), Constant( 5 ) ), Invoke( Lambda<Func<int>>( Field( LocalP, "V" ) ) ), Call( typeof( Holder ), "Run", null, Lambda<Action>( Call( LocalP, "Bump", null ) ) ), Field( LocalP, "V" ) ),
        ["captured/ref"] = () => Block( [LocalI], Assign( LocalI, Constant( 1 ) ), Call( typeof( Holder ), "Run", null, Lambda<Action>( Call( Ref, LocalI ) ) ), Call( Ref, LocalI ), LocalI ),
        ["refelem/array"] = () => Call( Ref, ArrayAccess( Field( H, "Ints" ), Constant( 1 ) ) ),
        ["refelem/string"] = () => Call( typeof( Holder ), "RefS", null, ArrayAccess( Field( H, "Strs" ), Constant( 0 ) ) ),
        ["refelem/stringidx"] = () => Call( typeof( Holder ), "RefS", null, ArrayIndex( Field( H, "Strs" ), Constant( 0 ) ) ),
        ["refelem/grid"] = () => Call( Ref, ArrayAccess( Field( H, "IntGrid" ), Constant( 0 ), Constant( 1 ) ) ),
        ["refelem/get"] = () => Call( Ref, ArrayIndex( Field( H, "IntGrid" ), Constant( 0 ), Constant( 1 ) ) ),
        ["ref/static"] = () => Call( Ref, Field( null, typeof( Holder ), "SI" ) ),
        ["ref/prop"] = () => Call( Ref, Property( H, "PI" ) ),
        ["ref/staticprop"] = () => Call( Ref, Property( null, typeof( Holder ), "SPI" ) ),
        ["ref/listitem"] = () => Call( Ref, Property( Field( H, "IntList" ), "Item", Constant( 0 ) ) ),
        ["ref/getonly"] = () => Call( Ref, Property( H, "GetOnly" ) ),
        ["ref/const"] = () => Call( Ref, Constant( 4 ) ),
        ["ref/void"] = () => Block( Call( typeof( Holder ), "RefVoid", null, Property( H, "PI" ) ), Constant( 1 ) ),
        ["ref/two"] = () => Call( typeof( Holder ), "RefTwo", null, Property( H, "PI" ), Field( H, "FI" ) ),
        ["ref/new"] = () => New( typeof( C ).GetConstructors()[0], Field( H, "FI" ) ),
        ["ref/newprop"] = () => New( typeof( C ).GetConstructors()[0], Property( H, "PI" ) ),
        ["ref/invoke"] = () => Invoke( Field( H, "Del" ), Field( H, "FI" ) ),
        ["ref/invokeprop"] = () => Invoke( Field( H, "Del" ), Property( H, "PI" ) ),
        ["ref/nullitem"] = () => Call( Ref, Field( Unbox( Field( H, "Boxed" ), typeof( P ) ), "V" ) ),
        ["init/struct"] = () => MemberInit( New( typeof( P ) ), Bind( V, Constant( 9 ) ) ),
        ["init/structprop"] = () => MemberInit( New( typeof( P ) ), Bind( typeof( P ).GetProperty( "Q" )!, Constant( 9 ) ) ),
        ["init/nested"] = () => MemberInit( New( typeof( Holder ) ), MemberBind( typeof( Holder ).GetField( "One" )!, Bind( V, Constant( 9 ) ) ) ),
        ["init/nestedstruct"] = () => Field( Field( MemberInit( New( typeof( O ) ), MemberBind( typeof( O ).GetField( "In" )!, Bind( V, Constant( 9 ) ) ) ), "In" ), "V" ),
        ["init/listinstruct"] = () => Property( Field( MemberInit( New( typeof( ListHolder ) ), Bind( typeof( ListHolder ).GetField( "List" )!, New( typeof( List<int> ) ) ), ListBind( typeof( ListHolder ).GetField( "List" )!, ElementInit( typeof( List<int> ).GetMethod( "Add" )!, Constant( 3 ) ) ) ), "List" ), "Count" ),
        ["init/liststruct"] = () => Field( ListInit( New( typeof( Adder ) ), ElementInit( typeof( Adder ).GetMethod( "Add" )!, Constant( 3 ) ), ElementInit( typeof( Adder ).GetMethod( "Add" )!, Constant( 4 ) ) ), "Total" ),
        ["null/call"] = () => Call( Constant( null, typeof( C ) ), "NoThis", null ),
        ["null/prop"] = () => Property( Constant( null, typeof( C ) ), "Fixed" ),
        ["nullable/hasvalue"] = () => Block( Assign( Field( H, "Nul" ), Constant( 4, typeof( int? ) ) ), Property( Field( H, "Nul" ), "Value" ) ),
        ["iface/set"] = () => Block( [LocalP], Assign( Property( LocalP, "Value" ), Constant( 6 ) ), Property( LocalP, "Value" ) ),
        ["iface/index"] = () => Block( [LocalP], Assign( Property( LocalP, "Item", Constant( 2 ) ), Constant( 6 ) ), Property( LocalP, "Item", Constant( 0 ) ) ),
        ["ternary/call"] = () => Call( Condition( Constant( true ), Field( H, "One" ), Field( H, "One" ) ), "Bump", null ),
        ["try/ref"] = () => Block( Call( typeof( Holder ), "Ref2", null, ArrayAccess( Field( H, "Ints" ), Constant( 1 ) ), TryCatch( Constant( 3 ), Catch( typeof( Exception ), Constant( 4 ) ) ) ), Constant( 1 ) ),
        ["try/assign"] = () => Assign( Field( ArrayAccess( Field( H, "Items" ), Constant( 0 ) ), "V" ), TryCatch( Constant( 3 ), Catch( typeof( Exception ), Constant( 4 ) ) ) ),
        ["captured/nested"] = () => Block( [LocalO], Call( typeof( Holder ), "Run", null, Lambda<Action>( Assign( Field( Field( LocalO, "In" ), "V" ), Constant( 7 ) ) ) ), Field( Field( LocalO, "In" ), "V" ) ),
        ["order/grid"] = () => Assign( ArrayAccess( Field( H, "IntGrid" ), Log( "a", 0 ), Log( "b", 1 ) ), Log( "c", 7 ) ),
        ["inherited/GetType"] = () => Call( Constant( 5L ), typeof( object ).GetMethod( "GetType" )! ),
        ["inherited/GetType of a field"] = () => Call( Field( H, "One" ), typeof( object ).GetMethod( "GetType" )! ),
        ["inherited/GetType of a nullable"] = () => Call( Constant( 5, typeof( int? ) ), typeof( object ).GetMethod( "GetType" )! ),
        ["inherited/GetType of null"] = () => Call( Constant( null, typeof( int? ) ), typeof( object ).GetMethod( "GetType" )! ),
        ["inherited/HasFlag"] = () => Call( Constant( FileAccess.ReadWrite ), typeof( Enum ).GetMethod( "HasFlag" )!, Convert( Constant( FileAccess.Read ), typeof( Enum ) ) ),
        ["inherited/ToString"] = () => Call( Constant( DayOfWeek.Friday ), typeof( object ).GetMethod( "ToString" )! ),
        ["inherited/Equals"] = () => Call( Field( H, "One" ), typeof( object ).GetMethod( "Equals", [typeof( object )] )!, Convert( Field( H, "One" ), typeof( object ) ) ),
        ["order/array"] = () => Assign( ArrayAccess( Field( H, "Ints" ), Log( "a", 0 ) ), Log( "c", 7 ) ),
        ["order/list"] = () => Assign( Property( Field( H, "IntList" ), "Item", Log( "a", 0 ) ), Log( "c", 7 ) ),
        ["order/ref list"] = () => Call( Ref, Property( Field( H, "IntList" ), "Item", Log( "a", 0 ) ) ),
        ["order/grid statement"] = () => Block( Assign( ArrayAccess( Field( H, "IntGrid" ), Log( "a", 0 ), Log( "b", 1 ) ), Log( "c", 7 ) ), Constant( 1 ) )
    };

    public static IEnumerable<object[]> PlacesAndChanges =>
        from place in Places.Keys from change in Changes.Keys select new object[] { place, change };

    public static IEnumerable<object[]> CaseNames => Cases.Keys.Select( name => new object[] { name } );

    [TestMethod]
    [DynamicData( nameof( PlacesAndChanges ) )]
    public void Change_ShouldReachTheSamePlace( string place, string change )
    {
        AssertSame( () => Changes[change]( Places[place]() ) );
    }

    [TestMethod]
    [DynamicData( nameof( CaseNames ) )]
    public void Expression_ShouldLeaveTheSameState( string name )
    {
        AssertSame( Cases[name] );
    }

    [TestMethod]
    [DataRow( "read" )]
    [DataRow( "assign" )]
    [DataRow( "stmt" )]
    [DataRow( "add" )]
    [DataRow( "inc" )]
    [DataRow( "pass" )]
    [DataRow( "try" )]
    [DataRow( "struct" )]
    [DataRow( "structread" )]
    [DataRow( "structcall" )]
    [DataRow( "structset" )]
    [DataRow( "string" )]
    [DataRow( "stringlen" )]
    [DataRow( "stringset" )]
    public void ByRefParameter_ShouldReadAndWriteTheCallersValue( string name )
    {
        foreach ( var compiler in new[] { CompilerType.System, CompilerType.Hyperbee } )
        {
            var (result, value) = ByRef( name, compiler );
            var (expectedResult, expectedValue) = ByRef( name, CompilerType.System );

            Assert.AreEqual( expectedResult, result, compiler.ToString() );
            Assert.AreEqual( expectedValue, value, compiler.ToString() );
        }
    }

    [TestMethod]
    public void InitializeMembers_ShouldBeRefused_WhenAPropertyGivesACopy()
    {
        var body = MemberInit( New( typeof( Holder ) ), MemberBind( typeof( Holder ).GetProperty( "Prop" )!, Bind( V, Constant( 9 ) ) ) );
        var lambda = Lambda<Func<Holder>>( body );

        Assert.ThrowsExactly<InvalidOperationException>( () => lambda.Compile() );
        Assert.ThrowsExactly<InvalidOperationException>( () => HyperbeeCompiler.Compile( lambda ) );
    }

    private static void AssertSame( Func<Expression> make )
    {
        var expected = Run( make(), lambda => lambda.Compile() );

        Assert.AreEqual( expected, Run( make(), lambda => HyperbeeCompiler.Compile( lambda ) ), "Compile" );
        Assert.AreEqual( expected, Run( make(), ToMethod ), "CompileToMethod" );
    }

    private static string Run( Expression body, Func<Expression<Func<Holder, object?>>, Func<Holder, object?>> compile )
    {
        Holder.S = new P { V = 1 };
        Holder.SI = Holder.SPI = 1;
        Holder.Trace = "";

        var holder = new Holder();
        var run = compile( Lambda<Func<Holder, object?>>( Convert( body, typeof( object ) ), H ) );

        try
        {
            return $"{run( holder )} | {holder}";
        }
        catch ( NullReferenceException )
        {
            return "null instance";
        }
    }

    private static Func<Holder, object?> ToMethod( Expression<Func<Holder, object?>> lambda )
    {
        var assembly = AssemblyBuilder.DefineDynamicAssembly( new AssemblyName( "InPlace" ), AssemblyBuilderAccess.Run );
        var type = assembly.DefineDynamicModule( "InPlace" ).DefineType( "Program", TypeAttributes.Public );
        var method = type.DefineMethod( "Run", MethodAttributes.Public | MethodAttributes.Static, typeof( object ), [typeof( Holder )] );

        HyperbeeCompiler.CompileToMethod( lambda, method );

        return type.CreateType().GetMethod( "Run" )!.CreateDelegate<Func<Holder, object?>>();
    }

    private static (string?, string?) ByRef( string name, CompilerType compiler )
    {
        var ri = Parameter( typeof( int ).MakeByRefType(), "r" );
        var rp = Parameter( typeof( P ).MakeByRefType(), "r" );
        var rs = Parameter( typeof( string ).MakeByRefType(), "r" );

        return name switch
        {
            "read" => RunWith( ri, 5, Add( ri, Constant( 1 ) ) ),
            "assign" => RunWith( ri, 5, Assign( ri, Constant( 9 ) ) ),
            "stmt" => RunWith( ri, 5, Block( Assign( ri, Constant( 9 ) ), Constant( 1 ) ) ),
            "add" => RunWith( ri, 5, AddAssign( ri, Constant( 9 ) ) ),
            "inc" => RunWith( ri, 5, PostIncrementAssign( ri ) ),
            "pass" => RunWith( ri, 5, Call( Ref, ri ) ),
            "try" => RunWith( ri, 5, Assign( ri, TryCatch( Constant( 3 ), Catch( typeof( Exception ), Constant( 4 ) ) ) ) ),
            "struct" => RunWith( rp, new P { V = 1 }, Assign( Field( rp, "V" ), Constant( 9 ) ) ),
            "structread" => RunWith( rp, new P { V = 1 }, Field( rp, "V" ) ),
            "structcall" => RunWith( rp, new P { V = 1 }, Call( rp, "Bump", null ) ),
            "structset" => RunWith( rp, new P { V = 1 }, Assign( rp, New( typeof( P ) ) ) ),
            "string" => RunWith( rs, "a", Call( typeof( Holder ), "RefS", null, rs ) ),
            "stringlen" => RunWith( rs, "abc", Property( rs, "Length" ) ),
            "stringset" => RunWith( rs, "a", Assign( rs, Constant( "zz" ) ) ),
            _ => throw new ArgumentOutOfRangeException( nameof( name ) )
        };

        (string?, string?) RunWith<T>( ParameterExpression parameter, T value, Expression body )
        {
            var run = Lambda<RefFunc<T>>( Convert( body, typeof( object ) ), parameter ).Compile( compiler );
            var result = run( ref value );

            return (result?.ToString(), value?.ToString());
        }
    }

    private static MethodCallExpression Log( string text, int value ) =>
        Call( typeof( Holder ), "Log", null, Constant( text ), Constant( value ) );

    public delegate object? RefFunc<T>( ref T value );

    public delegate int RefInt( ref int value );

    public interface IValue { int Value { get; set; } }

    public struct P : IValue
    {
        public int V;
        public int Value { get => V; set => V = value; }
        public int Q { get => V; set => V = value; }
        public int this[ int index ] { get => V; set => V = value * index; }
        public int Bump() => ++V;
        public override string ToString() => $"P{V}";
    }

    public struct O { public P In; }

    public struct ListHolder { public List<int> List; }

    public struct Adder : IEnumerable
    {
        public int Total;
        public void Add( int value ) => Total += value;
        public IEnumerator GetEnumerator() => throw new NotSupportedException();
    }

    public class C
    {
        private readonly int _x;

        public C( ref int value )
        {
            _x = value;
            value += 50;
        }

#pragma warning disable CA1822 // called on a null instance, which has to fail
        public int NoThis() => 3;
        public int Fixed => 3;
#pragma warning restore CA1822

        public override string ToString() => $"C{_x}";
    }

    public class Holder
    {
        public static P S;
        public static int SI;
        public static string Trace = "";
        public static int SPI { get; set; }

        public P[] Items = [new P { V = 1 }];
        public P[,] Grid = { { default, new P { V = 1 } } };
        public P One = new() { V = 1 };
        public O Out = new() { In = new P { V = 1 } };
        public O[] Outs = [new O { In = new P { V = 1 } }];
        public readonly P Ro = new() { V = 1 };
        public List<P> List = [new P { V = 1 }];
        public object Boxed = new P { V = 1 };
        public int[] Ints = [1, 2];
        public string[] Strs = ["a"];
        public int[,] IntGrid = { { 1, 2 } };
        public List<int> IntList = [1];
        public int FI = 1;
        public int? Nul;
        public RefInt Del = Ref;

        public P Prop { get; set; } = new() { V = 1 };
        public int PI { get; set; } = 1;
        public int GetOnly => 5;

        public static int Ref( ref int value ) => value += 100;
        public static int RefP( ref P value ) => value.V += 100;
        public static string RefS( ref string value ) => value += "!";
        public static void RefVoid( ref int value ) => value += 100;
        public static int Ref2( ref int value, int other ) => value += other;
        public static void Run( Action action ) => action();

        public static int RefTwo( ref int first, ref int second )
        {
            first += 10;
            second += 20;
            return first + second;
        }

        public static int Log( string text, int value )
        {
            Trace += text;
            return value;
        }

        public override string ToString() =>
            $"{Items[0]} {Grid[0, 1]} {One} {Out.In} {Outs[0].In} {Ro} {S} {Prop} {List[0]} {Boxed} {string.Join( ",", Ints )} "
            + $"{Strs[0]} {IntGrid[0, 0]},{IntGrid[0, 1]} {FI} {SI} {PI} {SPI} {IntList[0]} {Nul} {Trace}";
    }
}
