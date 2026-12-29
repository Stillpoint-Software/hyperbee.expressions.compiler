---
layout: default
title: Diagnostics
description: "Capture the intermediate representation (IR) of a compiled expression tree with CompilerDiagnostics, and read the listing."
nav_order: 4
---

# Diagnostics

`CompilerDiagnostics` provides hooks into the HEC compilation pipeline for debugging and inspection.
Pass an instance to `HyperbeeCompiler.Compile()` to capture intermediate representations.

---

## CompilerDiagnostics

```csharp
public class CompilerDiagnostics
{
    public Action<string>? IRCapture { get; init; }
}
```

| Property | Type | Description |
|----------|------|-------------|
| `IRCapture` | `Action<string>?` | Called after IR lowering and all optimization passes with a human-readable IR listing |

---

## Usage

### Capture IR to Console

```csharp
using Hyperbee.Expressions.Compiler;
using Hyperbee.Expressions.Compiler.Diagnostics;

var diagnostics = new CompilerDiagnostics
{
    IRCapture = ir => Console.WriteLine( ir )
};

var fn = HyperbeeCompiler.Compile( lambda, diagnostics );
```

### Capture IR to a String

```csharp
string? capturedIR = null;

var diagnostics = new CompilerDiagnostics
{
    IRCapture = ir => capturedIR = ir
};

HyperbeeCompiler.Compile( lambda, diagnostics );
Console.WriteLine( capturedIR );
```

### Capture IR to a File

```csharp
var diagnostics = new CompilerDiagnostics
{
    IRCapture = ir => File.WriteAllText( "ir_output.txt", ir )
};
```

---

## IR Listing Format

The captured IR listing is a human-readable text representation of the optimized instruction stream.

```
0000  LoadArg                 1
0001  LoadInt                 1
0002  Add
0003  Ret
```

Each line has the format:

```
{index:D4}  {Op,-22}  {operand}
```

For instructions with operands, the operand is shown with context:

| Instruction | Operand Format |
|-------------|----------------|
| `LoadArg` | The argument index. Argument 0 is the delegate's hidden target, so the first parameter is 1 |
| `LoadInt` | The integer value |
| `LoadConst` | `[idx] value` -- method, ctor, field, type, or constant value |
| `Call` / `CallVirt` | `[idx] Type.Method()` |
| `LoadLocal` / `StoreLocal` | `[idx] name (Type)` |
| `Branch` / `Label` | `L{label:D4} -> {target:D4}` |
| Type operations | `[idx] TypeName` |

If the lambda has locals, a `Locals:` section lists them after the instructions:

```
Locals:
  [0] Int32 result1
  [1] Int32 result2
```

---

## Example IR Output

For a simple addition lambda `(int x) => x + 1`:

```
0000  LoadArg                 1
0001  LoadInt                 1
0002  Add
0003  Ret
```

For a conditional lambda `(int x) => x > 0 ? x : 0`:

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

---

## Notes

- `IRCapture` fires once per `Compile()` call, after all optimization passes but before IL emission.
- The IR shown reflects the optimized form -- `PeepholePass`, `DeadCodePass`, and `StackSpillPass`
  have already run.
- To capture the unoptimized IR for comparison, you would need to run the lowerer manually, which
  is not part of the public API.
- `CompilerDiagnostics` is not thread-safe if the same instance is shared across concurrent
  `Compile()` calls with a stateful callback (e.g., appending to a list). Use per-call instances
  or synchronize externally.
