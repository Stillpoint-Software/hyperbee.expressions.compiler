using System.Reflection;
using System.Reflection.Emit;

namespace Hyperbee.Expressions.Compiler.Lowering;

/// <summary>
/// Copies a compiled delegate and gives the copy a target of its own. The copy has the same method, and is called as
/// fast as the original.
/// </summary>
/// <remarks>
/// .NET has no public way to do this, so it sets a private field. That is tried out once. Where it doesn't
/// work, <see cref="IsSupported"/> is false and the runtime has to bind each delegate.
/// </remarks>
internal static class DelegateCopier
{
    private static readonly Func<Delegate, object[]?, object[], Delegate>? Copier = CreateCopier();

    public static bool IsSupported => Copier != null;

    /// <summary>
    /// Copies a delegate. Its target must be a <see cref="ClosureTarget"/>, because nothing checks it, and
    /// the copy gets a new one.
    /// </summary>
    public static Delegate Copy( Delegate original, object[]? constants, object[] locals ) => Copier!( original, constants, locals );

    private static Func<Delegate, object[]?, object[], Delegate>? CreateCopier()
    {
        try
        {
            var target = typeof( Delegate ).GetField( "_target", BindingFlags.NonPublic | BindingFlags.Instance );
            var clone = typeof( object ).GetMethod( nameof( MemberwiseClone ), BindingFlags.NonPublic | BindingFlags.Instance );

            if ( target?.FieldType != typeof( object ) || clone == null )
                return null;

            // The first parameter is not used, but a delegate that is bound to an object is faster to call

            var method = new DynamicMethod( "CopyDelegate", typeof( Delegate ), [typeof( object ), typeof( Delegate ), typeof( object[] ), typeof( object[] )], typeof( DelegateCopier ).Module, skipVisibility: true );
            var il = method.GetILGenerator();

            il.Emit( OpCodes.Ldarg_1 );
            il.Emit( OpCodes.Call, clone );
            il.Emit( OpCodes.Dup );
            il.Emit( OpCodes.Ldarg_2 );
            il.Emit( OpCodes.Ldarg_3 );
            il.Emit( OpCodes.Newobj, ClosureTarget.Constructor );
            il.Emit( OpCodes.Stfld, target );
            il.Emit( OpCodes.Ret );

            var copier = (Func<Delegate, object[]?, object[], Delegate>) method.CreateDelegate( typeof( Func<Delegate, object[]?, object[], Delegate> ), new object() );

            return Works( copier ) ? copier : null;
        }
        catch ( Exception )
        {
            return null;
        }
    }

    // Copies a delegate of the kind that a closure is: a dynamic method that is bound to a closure

    private static bool Works( Func<Delegate, object[]?, object[], Delegate> copier )
    {
        var method = new DynamicMethod( "First", typeof( object ), [ClosureTarget.Type], typeof( DelegateCopier ).Module, skipVisibility: true );
        var il = method.GetILGenerator();

        il.Emit( OpCodes.Ldarg_0 );
        il.Emit( OpCodes.Ldfld, ClosureTarget.Locals );
        il.Emit( OpCodes.Ldc_I4_0 );
        il.Emit( OpCodes.Ldelem_Ref );
        il.Emit( OpCodes.Ret );

        object[] first = ["first"];
        object[] second = ["second"];
        var target = ClosureTarget.Create( null, first );

        var original = (Func<object>) method.CreateDelegate( typeof( Func<object> ), target );
        var copy = (Func<object>) copier( original, null, second );

        return copy.Target?.GetType() == ClosureTarget.Type && ReferenceEquals( copy(), second[0] )
            && ReferenceEquals( original.Target, target ) && ReferenceEquals( original(), first[0] );
    }
}
