using Hyperbee.Expressions.Compiler.IR;

namespace Hyperbee.Expressions.Compiler.Passes;

/// <summary>
/// Ensures the evaluation stack is empty at exception handling boundaries.
/// CIL requires the stack to be empty at BeginTry entry, and a jump requires the
/// same depth at both ends. The lowerer marks the places where the stack may not
/// be empty, and this pass replaces the markers with StoreLocal/LoadLocal pairs
/// that move the values to temporaries and back.
///
/// Additionally, this pass converts Branch instructions inside try/catch
/// blocks that target labels outside the exception block into Leave instructions.
/// </summary>
public static class StackSpillPass
{
    /// <summary>
    /// Run the stack spill pass over the IR instructions.
    /// </summary>
    public static void Run( IRBuilder ir )
    {
        ReplaceStackMarkers( ir );
        ConvertBranchesToLeaves( ir );
    }

    private static void ReplaceStackMarkers( IRBuilder ir )
    {
        var instructions = ir.Instructions;
        var hasMarker = false;

        for ( var i = 0; i < instructions.Count && !hasMarker; i++ )
            hasMarker = instructions[i].Op is IROp.SpillStack or IROp.RestoreStack or IROp.ClearStack;

        if ( !hasMarker )
            return;

        var output = new List<IRInstruction>( instructions.Count + 16 );
        var stack = new StackTypes( ir );
        var reached = Reachability.Find( ir );
        var spills = new Stack<int[]>( 4 );

        for ( var i = 0; i < instructions.Count; i++ )
        {
            var instruction = instructions[i];

            // Code that never runs, such as a switch case that an earlier one hides, leaves
            // nothing on the stack. It has no say in what the code after it finds there.

            if ( !reached[i] )
                stack.Stop();

            switch ( instruction.Op )
            {
                case IROp.SpillStack:
                {
                    // Temporaries are listed bottom first, and stored top first

                    var temps = new int[stack.Count];

                    for ( var t = temps.Length - 1; t >= 0; t-- )
                    {
                        temps[t] = ir.DeclareLocal( StackTypes.LocalType( stack.Pop() ), "$spill" );
                        output.Add( new IRInstruction( IROp.StoreLocal, temps[t] ) );
                    }

                    spills.Push( temps );
                    break;
                }

                case IROp.RestoreStack:
                {
                    var temps = spills.Pop();

                    if ( temps.Length == 0 || !stack.IsReachable )
                        break;

                    // The expression left its value, if it has one, on an empty stack

                    var result = -1;

                    if ( stack.Count > 0 )
                    {
                        result = ir.DeclareLocal( StackTypes.LocalType( stack.Pop() ), "$spillResult" );
                        output.Add( new IRInstruction( IROp.StoreLocal, result ) );
                    }

                    foreach ( var temp in temps )
                        Load( temp );

                    if ( result >= 0 )
                        Load( result );

                    break;
                }

                case IROp.ClearStack:
                    while ( stack.Count > 0 )
                    {
                        stack.Pop();
                        output.Add( new IRInstruction( IROp.Pop ) );
                    }
                    break;

                default:
                    if ( reached[i] )
                        stack.Apply( instruction );

                    output.Add( instruction );
                    break;
            }
        }

        ir.ReplaceAll( output );
        return;

        void Load( int local )
        {
            var load = new IRInstruction( IROp.LoadLocal, local );
            stack.Apply( load );
            output.Add( load );
        }
    }

    /// <summary>
    /// Scans for Branch instructions inside try/catch blocks that jump to
    /// labels outside the exception block, and converts them to Leave instructions.
    /// This is necessary because CIL requires 'leave' (not 'br') to exit
    /// protected regions.
    /// </summary>
    private static void ConvertBranchesToLeaves( IRBuilder ir )
    {
        var instructions = ir.Instructions;

        // Fast-exit: if no try blocks exist, there is nothing to convert
        var hasTry = false;
        for ( var i = 0; i < instructions.Count; i++ )
        {
            if ( instructions[i].Op == IROp.BeginTry )
            {
                hasTry = true;
                break;
            }
        }

        if ( !hasTry )
            return;

        // Build a list of exception block ranges
        var tryStack = new Stack<int>( 4 );
        var blockRanges = new List<(int Start, int End)>( 4 );
        for ( var i = 0; i < instructions.Count; i++ )
        {
            switch ( instructions[i].Op )
            {
                case IROp.BeginTry:
                    tryStack.Push( i );
                    break;
                case IROp.EndTryCatch:
                    if ( tryStack.Count > 0 )
                    {
                        var start = tryStack.Pop();
                        blockRanges.Add( (start, i) );
                    }
                    break;
            }
        }

        // For each Branch instruction, check if it is inside an exception block
        // and its target is outside that block. If so, convert to Leave.
        for ( var i = 0; i < ir.Instructions.Count; i++ )
        {
            var inst = ir.Instructions[i];
            if ( inst.Op != IROp.Branch )
                continue;

            var targetLabelIndex = inst.Operand;
            var targetInstruction = ir.Labels[targetLabelIndex].InstructionIndex;

            // Check if this Branch is inside any exception block whose range
            // does not contain the target
            foreach ( var (start, end) in blockRanges )
            {
                if ( i > start && i < end && ( targetInstruction <= start || targetInstruction >= end ) )
                {
                    // This Branch crosses an exception boundary -- convert to Leave
                    ir.ReplaceAt( i, new IRInstruction( IROp.Leave, targetLabelIndex ) );
                    break;
                }
            }
        }
    }
}
