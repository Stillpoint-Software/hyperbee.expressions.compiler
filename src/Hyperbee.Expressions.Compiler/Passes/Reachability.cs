using Hyperbee.Expressions.Compiler.IR;

namespace Hyperbee.Expressions.Compiler.Passes;

/// <summary>
/// Finds the instructions that can run.
/// </summary>
internal static class Reachability
{
    /// <summary>
    /// Follows the jumps from the start, until a sweep finds no label that was not known to be
    /// reached already. A handler is reached when its try is.
    /// </summary>
    public static bool[] Find( IRBuilder ir )
    {
        var instructions = ir.InstructionList;
        var reached = new bool[instructions.Count];
        var labels = new HashSet<int>();
        var tries = new Stack<bool>();
        int known;

        do
        {
            known = labels.Count;
            var reachable = true;

            for ( var i = 0; i < instructions.Count; i++ )
            {
                var inst = instructions[i];

                switch ( inst.Op )
                {
                    case IROp.Label:
                        reachable |= labels.Contains( inst.Operand );
                        break;

                    case IROp.BeginTry:
                        tries.Push( reachable );
                        break;

                    case IROp.BeginCatch or IROp.BeginFilter or IROp.BeginFilteredCatch or IROp.BeginFinally or IROp.BeginFault:
                        reachable = tries.TryPeek( out var entered ) && entered;
                        break;

                    case IROp.EndTryCatch:
                        reachable = tries.TryPop( out var ended ) && ended;
                        break;
                }

                reached[i] = reachable;

                if ( !reachable )
                    continue;

                if ( inst.Op == IROp.Switch )
                    labels.UnionWith( (int[]) ir.Operands[inst.Operand] );
                else if ( inst.Op is IROp.Leave or (>= IROp.Branch and <= IROp.BranchLessEqualUn) )
                    labels.Add( inst.Operand );

                if ( inst.Op is IROp.Branch or IROp.Leave or IROp.Ret or IROp.Throw or IROp.Rethrow )
                    reachable = false;
            }
        } while ( labels.Count != known );

        return reached;
    }
}
