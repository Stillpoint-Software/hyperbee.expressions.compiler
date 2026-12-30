---
layout: default
title: Optimization Passes
description: "The passes that Hyperbee.Expressions.Compiler runs over its intermediate representation before it emits IL, and what each one changes."
parent: How It Works
nav_order: 1
---

# Optimization Passes

After lowering, HEC runs three passes over the IR, in this order:

| Pass | Purpose |
|:-----|:--------|
| `StackSpillPass` | Makes code around exception blocks valid |
| `PeepholePass` | Replaces short sequences with shorter ones |
| `DeadCodePass` | Removes code that can't run |

## StackSpillPass

This pass is required for correct code. IL has two rules for exception blocks that expression trees don't have.

### Empty stack before a try

The evaluation stack must be empty when a `try` starts. In `a + ( try ... )`, the value of `a` is already on it. The pass stores such values in
temporary variables before the block, and loads them again after it.

### Leaving a block

Code can't jump out of a `try` or `catch` with an ordinary branch. The pass turns each such branch into a `leave` instruction.

## PeepholePass

This pass looks at two or three neighboring instructions at a time.

| Before | After |
|:-------|:------|
| Store a variable, then load it | Duplicate the value, then store it |
| Duplicate a value, store it, then discard the copy | Store it |
| Load a value, then discard it | Nothing |
| Box a value, then unbox it to the same type | Nothing |
| Compare, then branch on the result | One instruction that does both |
| Branch to the next instruction | Nothing, or discard the condition |

### Example

`x > 0 ? x : 0` compares and then branches. The pass joins the two into `BranchLessEqual`:

```
0000  LoadArg                 1
0001  LoadInt                 0
0002  BranchLessEqual         L0000 -> 0006
0003  LoadArg                 1
0004  Branch                  L0001 -> 0008
0005  Label                   L0000 -> 0006
0006  LoadInt                 0
0007  Label                   L0001 -> 0008
0008  Ret
```

### What it leaves alone

The pass does not compute constant expressions such as `2 + 3`, and it does not remove casts that aren't needed.

## DeadCodePass

This pass removes the instructions between a jump, `return` or `throw` and the next place that other code can reach. Such code appears when, for
example, one branch of a conditional always throws.

## Validation

Debug builds of the compiler also run `IRValidator`, which checks the depth of the stack and the target of every branch. The NuGet package is a
release build and does not run it.
