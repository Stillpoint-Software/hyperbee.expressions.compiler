using System.Linq.Expressions;
using System.Reflection;
using System.Reflection.Emit;
using Hyperbee.Expressions.CompilerServices;

namespace Hyperbee.Expressions.Compiler;

/// <summary>
/// Creates coroutine body delegates using the HEC IR pipeline.
/// Pass <see cref="Instance"/> to <see cref="CoroutineBuilderContext.SetScope"/> to opt into
/// HEC-compiled coroutine bodies when another compiler compiles the lambda around them.
/// </summary>
/// <example>
/// <code>
/// using ( CoroutineBuilderContext.SetScope( HyperbeeCoroutineDelegateBuilder.Instance ) )
/// {
///     var run = lambda.Compile(); // HEC compiles the bodies of the coroutine blocks
/// }
/// </code>
/// </example>
public sealed class HyperbeeCoroutineDelegateBuilder : ICoroutineDelegateBuilder, ICoroutineMethodBuilder
{
    /// <summary>
    /// Singleton instance.
    /// </summary>
    public static readonly ICoroutineDelegateBuilder Instance = new HyperbeeCoroutineDelegateBuilder();

    private HyperbeeCoroutineDelegateBuilder() { }

    /// <inheritdoc/>
    public Delegate Create( LambdaExpression lambda ) => HyperbeeCompiler.Compile( lambda );

    /// <inheritdoc/>
    public object[] Emit(
        IReadOnlyList<ParameterExpression> parameters,
        Expression body,
        Type returnType,
        MethodBuilder method,
        FieldInfo constantsField )
    {
        return HyperbeeCompiler.CompileToInstanceMethod( parameters, body, returnType, method, constantsField );
    }
}
