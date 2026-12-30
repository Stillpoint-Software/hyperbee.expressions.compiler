---
layout: default
title: Diagnostics
description: "Print the intermediate representation (IR) of a compiled expression tree with CompilerDiagnostics, and read the listing."
nav_order: 5
---

# Diagnostics

`CompilerDiagnostics` shows the instructions that HEC makes from an expression tree, just before they become IL. Use it to see what a tree
compiles to, or to report a problem with the compiler.

## Capture a listing

Set `IRCapture` to a function that takes the text, and pass the diagnostics to `Compile`:

```csharp
using System.Linq.Expressions;
using Hyperbee.Expressions.Compiler;
using Hyperbee.Expressions.Compiler.Diagnostics;

Expression<Func<int, int>> lambda = x => x + 1;

var diagnostics = new CompilerDiagnostics { IRCapture = Console.Write };

HyperbeeCompiler.Compile( lambda, diagnostics );
// Output: 0000  LoadArg                 1
// Output: 0001  LoadInt                 1
// Output: 0002  Add
// Output: 0003  Ret
```

### When it is called

`IRCapture` is called once for each call to `Compile`, after the [optimization passes](overview/passes.html). There is no public way to see the
instructions before the passes.

### Several compiles at once

The function runs on the thread that compiles. If threads share one `CompilerDiagnostics`, the function has to be thread-safe.

## Read a listing

Each line has the position of the instruction, its name, and its operand.

### Operands

| Instruction | Operand |
|:------------|:--------|
| `LoadArg` | The number of the argument. Argument 0 is the [target](overview/delegates.html#the-target), so the first parameter is 1 |
| `LoadInt` | The value |
| `LoadConst` | `[index] value` |
| `Call`, `CallVirt` | `[index] Type.Method()` |
| `LoadLocal`, `StoreLocal` | `[index] name (Type)` |
| `Box`, `Convert`, `CastClass` | `[index] Type` |
| `Branch`, `Label` | `L0000 -> 0006`, which is the number of the label and the position that it marks |

The index is a position in a table that the compiler keeps, and doesn't affect the result.

### Variables

A lambda with variables has a list of them after the instructions. This one adds 1 to `x`, stores the result and multiplies it by itself:

```csharp
using System.Linq.Expressions;
using Hyperbee.Expressions.Compiler;
using Hyperbee.Expressions.Compiler.Diagnostics;

var x = Expression.Parameter( typeof( int ), "x" );
var y = Expression.Variable( typeof( int ), "y" );

var lambda = Expression.Lambda<Func<int, int>>(
    Expression.Block(
        [y],
        Expression.Assign( y, Expression.Add( x, Expression.Constant( 1 ) ) ),
        Expression.Multiply( y, y ) ),
    x );

HyperbeeCompiler.Compile( lambda, new CompilerDiagnostics { IRCapture = Console.Write } );
```

```
0000  LoadArg                 1
0001  LoadInt                 1
0002  Add
0003  Dup
0004  Dup
0005  StoreLocal              [0] y (Int32)
0006  Mul
0007  Ret

Locals:
  [0] Int32 y
```

### Branches

A conditional becomes branches and labels. This is `( int x ) => x > 0 ? x : 0`:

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
