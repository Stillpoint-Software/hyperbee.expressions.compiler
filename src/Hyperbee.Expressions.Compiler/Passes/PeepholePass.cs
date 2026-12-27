using Hyperbee.Expressions.Compiler.IR;

namespace Hyperbee.Expressions.Compiler.Passes;

/// <summary>
/// Small-window pattern matching over the IR instruction list.
/// Removes redundant load/store pairs, dead loads, identity box/unbox
/// round-trips, and branches to the immediately following label.
/// </summary>
public static class PeepholePass
{
    /// <summary>
    /// Run the peephole optimization pass. Returns true if any modifications were made.
    /// </summary>
    public static bool Run( IRBuilder ir )
    {
        var modified = false;
        var instructions = ir.InstructionList;

        for ( var i = 0; i < instructions.Count - 1; i++ )
        {
            var a = instructions[i];
            var b = instructions[i + 1];

            // Pattern 1: StoreLocal X; LoadLocal X -> Dup; StoreLocal X
            // Saves an unnecessary reload from the local variable slot.
            if ( a.Op == IROp.StoreLocal && b.Op == IROp.LoadLocal && a.Operand == b.Operand )
            {
                ir.InsertAt( i, new IRInstruction( IROp.Dup ) );
                ir.RemoveAt( i + 2 ); // remove the LoadLocal
                modified = true;
                continue;
            }

            // Pattern 2: LoadConst; Pop -> remove both (dead constant load)
            if ( ( a.Op == IROp.LoadConst || a.Op == IROp.LoadInt ) && b.Op == IROp.Pop )
            {
                ir.RemoveAt( i );
                ir.RemoveAt( i ); // b is now at position i
                i--;
                modified = true;
                continue;
            }

            // Pattern 3: LoadNull; Pop -> remove both (dead null load)
            if ( a.Op == IROp.LoadNull && b.Op == IROp.Pop )
            {
                ir.RemoveAt( i );
                ir.RemoveAt( i );
                i--;
                modified = true;
                continue;
            }

            // Pattern 4: Box T; UnboxAny T -> nop (identity roundtrip when same operand)
            if ( a.Op == IROp.Box && b.Op == IROp.UnboxAny && a.Operand == b.Operand )
            {
                ir.RemoveAt( i );
                ir.RemoveAt( i );
                i--;
                modified = true;
                continue;
            }

            // Pattern 5: LoadLocal X; Pop -> remove both (dead local load)
            if ( a.Op == IROp.LoadLocal && b.Op == IROp.Pop )
            {
                ir.RemoveAt( i );
                ir.RemoveAt( i );
                i--;
                modified = true;
                continue;
            }

            // Pattern 6: Dup; Pop -> remove both (pointless duplicate)
            if ( a.Op == IROp.Dup && b.Op == IROp.Pop )
            {
                ir.RemoveAt( i );
                ir.RemoveAt( i );
                i--;
                modified = true;
                continue;
            }

            // Pattern 7: Branch to next instruction -> remove (branch to fallthrough)
            if ( a.Op == IROp.Branch && i + 1 < instructions.Count
                && b.Op == IROp.Label && b.Operand == a.Operand )
            {
                ir.RemoveAt( i );
                i--;
                modified = true;
                continue;
            }

            // Pattern 8: Dup; StoreLocal X; Pop -> StoreLocal X
            // When an assignment's value is duplicated for "returns a value" semantics
            // but the caller immediately discards it (e.g. block in void context).
            if ( a.Op == IROp.Dup && b.Op == IROp.StoreLocal
                && i + 2 < instructions.Count
                && instructions[i + 2].Op == IROp.Pop )
            {
                ir.RemoveAt( i + 2 ); // remove Pop
                ir.RemoveAt( i );     // remove Dup (StoreLocal shifts to i)
                i--;
                modified = true;
                continue;
            }

            // Pattern 9: Comparison + BranchTrue/BranchFalse -> fused branch opcode
            // Maps 2-instruction compare-then-branch into a single CIL fused branch.
            var fused = TryFuseComparisonBranch( a, b.Op );
            if ( fused != IROp.Nop )
            {
                ir.ReplaceAt( i, new IRInstruction( fused, b.Operand ) );
                ir.RemoveAt( i + 1 );
                modified = true;
                continue;
            }
        }

        return RemoveEmptyJumps( ir ) || modified;
    }

    /// <summary>
    /// Removes the jumps to what comes next anyway. A conditional one only takes its operands off the
    /// stack. The .NET runtime can crash on such a jump: it does before a try with a filter and a finally.
    /// </summary>
    private static bool RemoveEmptyJumps( IRBuilder ir )
    {
        var modified = false;
        var instructions = ir.InstructionList;

        // From the end, as a jump can be empty once the one after it is gone

        for ( var i = instructions.Count - 1; i >= 0; i-- )
        {
            var operands = JumpOperands( instructions[i].Op );

            if ( operands < 0 || !IsNext( instructions, i + 1, instructions[i].Operand ) )
                continue;

            ir.RemoveAt( i );

            for ( var j = 0; j < operands; j++ )
                ir.InsertAt( i, new IRInstruction( IROp.Pop ) );

            modified = true;
        }

        return modified;
    }

    private static bool IsNext( List<IRInstruction> instructions, int index, int label )
    {
        for ( ; index < instructions.Count && instructions[index].Op == IROp.Label; index++ )
        {
            if ( instructions[index].Operand == label )
                return true;
        }

        return false;
    }

    // How many values a jump takes off the stack, or -1 for what isn't a jump

    private static int JumpOperands( IROp op ) => op switch
    {
        IROp.Branch => 0,
        IROp.BranchTrue or IROp.BranchFalse => 1,
        IROp.BranchEqual or IROp.BranchNotEqual or
        IROp.BranchLessThan or IROp.BranchLessThanUn or IROp.BranchLessEqual or IROp.BranchLessEqualUn or
        IROp.BranchGreaterThan or IROp.BranchGreaterThanUn or IROp.BranchGreaterEqual or IROp.BranchGreaterEqualUn => 2,
        _ => -1
    };

    /// <summary>
    /// Returns the fused IROp for a comparison followed by a conditional branch,
    /// or IROp.Nop if no fusion is possible.
    /// </summary>
    private static IROp TryFuseComparisonBranch( IRInstruction compare, IROp branch )
    {
        // With NaN, neither < nor >= is true. The unordered jump is taken for NaN, as the
        // branch is when the comparison is false. For integers it would compare as unsigned.
        var mayBeNaN = compare.Op is (IROp.Clt or IROp.Cgt) && compare.Operand != 0;

        return (compare.Op, branch) switch
        {
            (IROp.Clt, IROp.BranchFalse) when mayBeNaN => IROp.BranchGreaterEqualUn,
            (IROp.Cgt, IROp.BranchFalse) when mayBeNaN => IROp.BranchLessEqualUn,
            (IROp.Ceq, IROp.BranchTrue)    => IROp.BranchEqual,
            (IROp.Ceq, IROp.BranchFalse)   => IROp.BranchNotEqual,
            (IROp.Clt, IROp.BranchTrue)    => IROp.BranchLessThan,
            (IROp.CltUn, IROp.BranchTrue)  => IROp.BranchLessThanUn,
            (IROp.Cgt, IROp.BranchTrue)    => IROp.BranchGreaterThan,
            (IROp.CgtUn, IROp.BranchTrue)  => IROp.BranchGreaterThanUn,
            (IROp.Clt, IROp.BranchFalse)   => IROp.BranchGreaterEqual,
            (IROp.CltUn, IROp.BranchFalse) => IROp.BranchGreaterEqualUn,
            (IROp.Cgt, IROp.BranchFalse)   => IROp.BranchLessEqual,
            (IROp.CgtUn, IROp.BranchFalse) => IROp.BranchLessEqualUn,
            _ => IROp.Nop
        };
    }
}
