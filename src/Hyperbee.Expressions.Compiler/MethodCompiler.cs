using System.Linq.Expressions;
using System.Reflection;
using System.Reflection.Emit;
using Hyperbee.Expressions.Compiler.Emission;
using Hyperbee.Expressions.Compiler.IR;
using Hyperbee.Expressions.Compiler.Lowering;
using Hyperbee.Expressions.CompilerServices;

namespace Hyperbee.Expressions.Compiler;

/// <summary>
/// Compiles an expression tree into a method, with nothing left in memory that the method
/// needs. That is what lets the method's assembly be saved to a file.
/// </summary>
/// <remarks>
/// While a tree compiles, this is also the ambient coroutine builder. An async or enumerable
/// block then puts its state machine in the same module, and its body is compiled here too.
/// </remarks>
internal sealed class MethodCompiler : ICoroutineDelegateBuilder, ICoroutineMethodBuilder, ICoroutineModuleProvider
{
    // Shared, because two methods of one type can have the same name
    private static int __nestedCount;

    private readonly List<MethodBuilder> _unfinished = [];

    private MethodCompiler( ModuleBuilder module ) => Module = module;

    public ModuleBuilder Module { get; }

    public static void Compile( LambdaExpression lambda, MethodBuilder method )
    {
        var compiler = new MethodCompiler( (ModuleBuilder) method.Module );

        // The scan is false only for a plain body, which has no lambda and no block in it
        if ( !HyperbeeCompiler.ScanForNonEmbeddableConstants( lambda.Body ) )
        {
            compiler.EmitBody( lambda.Parameters, lambda.Body, lambda.ReturnType, method );
            return;
        }

        var previous = CoroutineBuilderContext.Exchange( compiler );

        try
        {
            lambda = ConstantBranchEliminator.Eliminate( lambda );
            lambda = ExtensionReducer.Reduce( lambda );
            lambda = CoroutineClosureRewriter.Rewrite( lambda );

            compiler.EmitBody( lambda.Parameters, lambda.Body, lambda.ReturnType, method );
        }
        catch
        {
            compiler.CloseUnfinished();
            throw;
        }
        finally
        {
            CoroutineBuilderContext.Exchange( previous );
        }
    }

    object[] ICoroutineMethodBuilder.Emit(
        IReadOnlyList<ParameterExpression> parameters,
        Expression body,
        Type returnType,
        MethodBuilder method,
        FieldInfo constantsField )
    {
        EmitBody( parameters, body, returnType, method );
        return [];
    }

    Delegate ICoroutineDelegateBuilder.Create( LambdaExpression lambda ) =>
        throw new NotSupportedException( "A delegate can't be written to a method." );

    private void EmitBody( IReadOnlyList<ParameterExpression> parameters, Expression body, Type returnType, MethodBuilder method )
    {
        HashSet<ParameterExpression>? captured = null;

        if ( HyperbeeCompiler.NeedsCaptureScanning( body ) )
        {
            // The body of a coroutine block comes straight here, so it is not reduced yet
            body = ExtensionReducer.Reduce( body );
            captured = CaptureScanner.FindCapturedVariables( parameters, body );
        }

        var ir = new IRBuilder();
        var lowerer = new ExpressionLowerer( ir, captured, ( nestedParameters, nestedBody, nestedReturn ) =>
            EmitNested( method, nestedParameters, nestedBody, nestedReturn ) );

        lowerer.Lower( parameters, body, returnType, argOffset: 0 );

        HyperbeeCompiler.TransformIR( ir, returnType == typeof( void ) );

        ILEmissionPass.Run( ir, method.GetILGenerator(), hasConstantsArray: false, constantIndices: null );
    }

    private MethodBuilder EmitNested( MethodBuilder outer, IReadOnlyList<ParameterExpression> parameters, Expression body, Type returnType )
    {
        var type = outer.DeclaringType as TypeBuilder
            ?? throw new NotSupportedException( "A nested lambda needs a method that belongs to a type." );

        var types = new Type[parameters.Count];

        for ( var i = 0; i < types.Length; i++ )
            types[i] = parameters[i].IsByRef ? parameters[i].Type.MakeByRefType() : parameters[i].Type;

        var method = type.DefineMethod(
            $"<{outer.Name}>lambda_{Interlocked.Increment( ref __nestedCount )}",
            MethodAttributes.Assembly | MethodAttributes.Static | MethodAttributes.HideBySig,
            returnType,
            types );

        _unfinished.Add( method );
        EmitBody( parameters, body, returnType, method );
        _unfinished.Remove( method );

        return method;
    }

    // A type can't be created while one of its methods has no body, and the caller may still
    // want the type after a failure.

    private void CloseUnfinished()
    {
        foreach ( var method in _unfinished )
        {
            var il = method.GetILGenerator();
            il.Emit( OpCodes.Ldnull );
            il.Emit( OpCodes.Throw );
        }
    }
}
