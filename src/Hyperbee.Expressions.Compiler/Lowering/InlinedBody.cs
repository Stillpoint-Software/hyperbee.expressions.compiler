using System.Linq.Expressions;

namespace Hyperbee.Expressions.Compiler.Lowering;

/// <summary>
/// The body of a lambda that runs in place. Its labels are its own, so the lowerer has to know where
/// it starts. Only <see cref="InvocationInliner"/> makes one, and only for the lowerer.
/// </summary>
internal sealed class InlinedBody( Expression body ) : Expression
{
    public Expression Body { get; } = body;

    public override ExpressionType NodeType => ExpressionType.Extension;
    public override Type Type => Body.Type;
}
