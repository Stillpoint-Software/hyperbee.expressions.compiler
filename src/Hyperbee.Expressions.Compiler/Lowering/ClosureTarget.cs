using System.Reflection;
#if NET10_0_OR_GREATER
using System.Runtime.CompilerServices;
#endif

namespace Hyperbee.Expressions.Compiler.Lowering;

/// <summary>
/// The target of a compiled delegate: the Closure class of .NET, which its own compiler uses too. So code
/// that inspects a delegate finds the constants and the captured variables in the same place.
/// </summary>
/// <remarks>
/// The class is public in every .NET, but only the reference assembly of .NET 11 has it. So this finds it
/// by name.
/// </remarks>
internal static class ClosureTarget
{
    private const string TypeName = "System.Runtime.CompilerServices.Closure, System.Linq.Expressions";

    public static readonly Type Type = Type.GetType( TypeName, throwOnError: true )!;

    public static readonly ConstructorInfo Constructor = Type.GetConstructor( [typeof( object[] ), typeof( object[] )] )!;

    /// <summary>The field with the constants, an array of objects.</summary>
    public static readonly FieldInfo Constants = Type.GetField( "Constants" )!;

    /// <summary>The field with the boxes of the captured variables, an array of objects.</summary>
    public static readonly FieldInfo Locals = Type.GetField( "Locals" )!;

#if NET10_0_OR_GREATER
    [UnsafeAccessor( UnsafeAccessorKind.Constructor )]
    [return: UnsafeAccessorType( TypeName )]
    public static extern object Create( object[]? constants, object[]? locals );
#else
    public static object Create( object[]? constants, object[]? locals ) => Constructor.Invoke( [constants, locals] );
#endif
}
