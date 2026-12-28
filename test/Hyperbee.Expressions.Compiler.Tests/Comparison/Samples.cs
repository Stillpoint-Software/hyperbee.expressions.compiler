using System.Numerics;
using System.Reflection;
using System.Runtime.CompilerServices;

namespace Hyperbee.Expressions.Compiler.Tests.Comparison;

/// <summary>
/// The types that programs are made with, and the values of each that are most likely to go wrong.
/// </summary>
internal static class Samples
{
    private static readonly Type[] Plain =
    [
        typeof( bool ), typeof( char ), typeof( sbyte ), typeof( byte ), typeof( short ), typeof( ushort ), typeof( int ), typeof( uint ),
        typeof( long ), typeof( ulong ), typeof( nint ), typeof( nuint ), typeof( float ), typeof( double ), typeof( decimal ),
        typeof( Half ), typeof( Int128 ), typeof( DateTime ), typeof( Guid ),
        typeof( Small ), typeof( Signed ), typeof( Normal ), typeof( Large ),
        typeof( Counter ), typeof( Money )
    ];

    private static readonly Type[] References = [typeof( string ), typeof( object ), typeof( IComparable ), typeof( ValueType ), typeof( Enum ), typeof( int[] )];

    public static readonly Type[] WholeNumbers =
        [typeof( sbyte ), typeof( byte ), typeof( short ), typeof( ushort ), typeof( int ), typeof( uint ), typeof( long ), typeof( ulong )];

    public static readonly Type[] Types = [.. Plain, .. Plain.Select( NullableOf ), .. References];

    private static readonly MethodInfo NumberMethod = typeof( Samples ).GetMethod( nameof( Number ), BindingFlags.NonPublic | BindingFlags.Static )!;

    private static readonly Dictionary<Type, object?[]> Known = Types.ToDictionary( x => x, Create );

    public static Type NullableOf( Type type ) => typeof( Nullable<> ).MakeGenericType( type );

    /// <summary>
    /// The sample values of a type. The first is its default. They are copies, because .NET's interpreter
    /// can change the struct that a constant holds, and the next program would see that.
    /// </summary>
    public static object?[] Of( Type type ) => Array.ConvertAll( Known[type], x => x is int[] items ? items.Clone() : RuntimeHelpers.GetObjectValue( x ) );

    /// <summary>The name of a type as a program would write it.</summary>
    public static string NameOf( Type type ) => Nullable.GetUnderlyingType( type ) is { } underlying ? $"{underlying.Name}?" : type.Name;

    private static T Number<T>( int value ) where T : INumberBase<T> => T.CreateChecked( value );

    private static object?[] Create( Type type )
    {
        if ( Nullable.GetUnderlyingType( type ) is { } underlying )
            return [null, .. Create( underlying )];

        if ( type == typeof( string ) )
            return [null, "a", "b", ""];

        if ( type == typeof( int[] ) )
            return [null, new[] { 1, 2 }];

        if ( type == typeof( Enum ) )
            return [null, Normal.One, Small.One];

        if ( type == typeof( ValueType ) )
            return [null, 5, Normal.One, new Counter( 3 )];

        if ( !type.IsValueType )
            return [null, 5, "a", Normal.One, 2.5];

        if ( type == typeof( bool ) )
            return [false, true];

        if ( type == typeof( char ) )
            return ['\0', 'a', char.MaxValue];

        if ( type == typeof( DateTime ) )
            return [default( DateTime ), new DateTime( 2026, 1, 2 ), DateTime.MaxValue];

        if ( type == typeof( Guid ) )
            return [Guid.Empty, new Guid( 1, 2, 3, new byte[8] )];

        if ( type == typeof( Counter ) )
            return [default( Counter ), new Counter( 1 ), new Counter( 3 )];

        if ( type == typeof( Money ) )
            return [default( Money ), new Money( 1 ), new Money( 3 ), new Money( -1 )];

        if ( type.IsEnum )
            return Create( Enum.GetUnderlyingType( type ) ).Select( x => (object?) Enum.ToObject( type, x! ) ).ToArray();

        // Numbers: small ones, the ends of the range, and what is special about a real number

        var values = new List<object?>();

        foreach ( var number in new[] { 0, 1, 3, 40, -1, -3 } )
        {
            try
            {
                values.Add( NumberMethod.MakeGenericMethod( type ).Invoke( null, [number] ) );
            }
            catch ( TargetInvocationException ex ) when ( ex.InnerException is OverflowException )
            {
                // no negative numbers
            }
        }

        foreach ( var name in new[] { "MinValue", "MaxValue", "NaN", "PositiveInfinity", "NegativeZero" } )
        {
            const BindingFlags all = BindingFlags.Public | BindingFlags.Static;

            if ( ( type.GetField( name, all )?.GetValue( null ) ?? type.GetProperty( name, all )?.GetValue( null ) ) is { } special )
                values.Add( special );
        }

        return values.Distinct().ToArray();
    }
}

public enum Small : byte { Zero, One, Three = 3 }
public enum Signed : sbyte { Zero, One, Three = 3 }
public enum Normal { Zero, One, Three = 3 }
public enum Large : ulong { Zero, One, Three = 3 }

public interface ICounter
{
    int Next();
}

/// <summary>A struct that can change, so that a program can lose the change.</summary>
public struct Counter( int value ) : ICounter
{
    public int Value = value;
    public int Next() => ++Value;
    public override readonly string ToString() => $"{Value}";
}

/// <summary>A struct with every operator.</summary>
public readonly struct Money( int value )
{
    public readonly int Value = value;

    public static Money operator +( Money x, Money y ) => new( x.Value + y.Value );
    public static Money operator -( Money x, Money y ) => new( x.Value - y.Value );
    public static Money operator *( Money x, Money y ) => new( x.Value * y.Value );
    public static Money operator /( Money x, Money y ) => new( x.Value / y.Value );
    public static Money operator %( Money x, Money y ) => new( x.Value % y.Value );
    public static Money operator &( Money x, Money y ) => new( x.Value & y.Value );
    public static Money operator |( Money x, Money y ) => new( x.Value | y.Value );
    public static Money operator ^( Money x, Money y ) => new( x.Value ^ y.Value );
    public static bool operator <( Money x, Money y ) => x.Value < y.Value;
    public static bool operator >( Money x, Money y ) => x.Value > y.Value;
    public static bool operator <=( Money x, Money y ) => x.Value <= y.Value;
    public static bool operator >=( Money x, Money y ) => x.Value >= y.Value;
    public static bool operator ==( Money x, Money y ) => x.Value == y.Value;
    public static bool operator !=( Money x, Money y ) => x.Value != y.Value;
    public static Money operator -( Money x ) => new( -x.Value );
    public static Money operator +( Money x ) => new( x.Value + 100 );
    public static Money operator !( Money x ) => new( x.Value == 0 ? 1 : 0 );
    public static Money operator ~( Money x ) => new( ~x.Value );
    public static Money operator ++( Money x ) => new( x.Value + 1 );
    public static Money operator --( Money x ) => new( x.Value - 1 );
    public static bool operator true( Money x ) => x.Value != 0;
    public static bool operator false( Money x ) => x.Value == 0;
    public static implicit operator int( Money x ) => x.Value;
    public static explicit operator Money( int x ) => new( x );
    public static explicit operator string( Money x ) => $"${x.Value}";
    public static explicit operator decimal?( Money x ) => x.Value == 1 ? null : x.Value;

    public override bool Equals( object? other ) => other is Money money && money.Value == Value;
    public override int GetHashCode() => Value;
    public override string ToString() => $"{Value}";
}

/// <summary>A class with a value in each kind of place.</summary>
public class Holder<T>
{
    [ThreadStatic]
    private static T? _shared;

    public static T Shared
    {
        get => _shared!;
        set => _shared = value;
    }

    public T Field = default!;
    public T Property { get; set; } = default!;
    public override string ToString() => $"{Comparer.Describe( Field )}/{Comparer.Describe( Property )}";
}

/// <summary>The same as a struct, which is copied where a class is not.</summary>
public struct StructHolder<T>
{
    public T Field;
    public T Property { get; set; }
    public override readonly string ToString() => $"{Comparer.Describe( Field )}/{Comparer.Describe( Property )}";
}

public delegate void ByReference<T>( ref T value );

/// <summary>What a program calls, for a value of any type.</summary>
public static class Calls
{
    public static MethodInfo Method( string name, params Type[] types )
    {
        var method = typeof( Calls ).GetMethod( name )!;
        return types.Length == 0 ? method : method.MakeGenericMethod( types );
    }

    public static T Same<T>( T value ) => value;
    public static T Read<T>( ref T value ) => value;
    public static T ReadIn<T>( in T value ) => value;
    public static T Set<T>( ref T place, T value ) => place = value;
    public static void Clear<T>( out T place ) => place = default!;
    public static bool AreEqual<T>( T x, T y ) => EqualityComparer<T>.Default.Equals( x, y );
    public static bool AreEqualIn<T>( in T x, in T y ) => EqualityComparer<T>.Default.Equals( x, y );
    public static T First<T>( in T x, in T y ) => x;
    public static T Swap<T>( ref T x, ref T y )
    {
        (x, y) = (y, x);
        return x;
    }
    public static string Join( int first, object? value, string last ) => $"{first}|{Comparer.Describe( value )}|{last}";
    public static object? ReadBoth( IRuntimeVariables variables, object? value )
    {
        var before = variables[0];
        variables[0] = value;
        return before;
    }
}
