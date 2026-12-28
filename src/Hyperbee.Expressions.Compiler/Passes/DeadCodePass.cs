using Hyperbee.Expressions.Compiler.IR;

namespace Hyperbee.Expressions.Compiler.Passes;

/// <summary>
/// Removes unreachable instructions that follow unconditional control transfers
/// (Branch, Ret, Throw, Leave, Rethrow) up to the next Label or exception block marker.
/// </summary>
public static class DeadCodePass
{
    /// <summary>
    /// Run the dead code elimination pass. Returns true if any instructions were removed.
    /// </summary>
    public static bool Run( IRBuilder ir )
    {
        var instructions = ir.InstructionList;
        var isReachable = true;
        var write = 0;

        // What stays moves down over what goes, so that the list is changed only once

        for ( var read = 0; read < instructions.Count; read++ )
        {
            var instruction = instructions[read];

            if ( IsBlockBoundary( instruction.Op ) )
                isReachable = true;

            if ( !isReachable )
                continue;

            instructions[write++] = instruction;

            if ( instruction.Op is IROp.Branch or IROp.Ret or IROp.Throw or IROp.Leave or IROp.Rethrow )
                isReachable = false;
        }

        if ( write == instructions.Count )
            return false;

        instructions.RemoveRange( write, instructions.Count - write );
        return true;
    }

    private static bool IsBlockBoundary( IROp op )
    {
        return op is IROp.Label
            or IROp.BeginTry
            or IROp.BeginCatch
            or IROp.BeginFilter
            or IROp.BeginFilteredCatch
            or IROp.BeginFinally
            or IROp.BeginFault
            or IROp.EndTryCatch;
    }
}
