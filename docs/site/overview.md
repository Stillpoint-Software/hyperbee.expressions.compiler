---
layout: default
title: How It Works
description: "How Hyperbee.Expressions.Compiler turns a .NET expression tree into a delegate: lowering, optimization passes, constants, and IL."
nav_order: 6
---

# How It Works

HEC first turns an expression tree into a flat list of simple instructions, the intermediate representation (IR). It then turns that list into
IL. A list is easier to improve than a tree, and that work happens before any IL exists.

## Compilation pipeline

```mermaid
flowchart TB
    IN(["LambdaExpression"])
    L["1 - Lower<br/>the tree becomes a list of IR instructions"]
    T["2 - Transform<br/>passes fix and shorten the list"]
    M["3 - Map<br/>constants that IL can't hold go into an array"]
    E["4 - Emit<br/>IR becomes IL in a DynamicMethod"]
    OUT(["Delegate"])

    IN --> L --> T --> M --> E --> OUT
```

### 1. Lower

`ExpressionLowerer` walks the tree and writes the instructions for each operation. Lambdas inside the tree get special treatment:

- **Invoked lambdas are inlined.** `Expression.Invoke( lambda, args )` runs the body in place, without a delegate. The System compiler does the
  same. A lambda with a `ref` parameter is not inlined.
- **Captured variables are shared.** A variable that a nested lambda uses moves to a place that both lambdas can reach. See
  [Delegates and Closures](overview/delegates.html).

### 2. Transform

Three passes go over the list. One makes exception blocks valid, and the other two remove instructions that aren't needed.
See [Optimization Passes](overview/passes.html).

### 3. Map

IL can hold a number or a string, but not a reference to an object that already exists. HEC puts such objects in an array that belongs to the
delegate, and the instructions refer to them by position.

### 4. Emit

`ILEmissionPass` writes each instruction as IL into a `DynamicMethod`, and creates the delegate from it.
[`CompileToMethod`](compile-to-method.html) writes to a `MethodBuilder` instead, and has no array of constants.

## IR instructions

Most instructions match one IL instruction. [Diagnostics](diagnostics.html) shows how to print them for a lambda of your own.

| Category | Examples |
|:---------|:---------|
| Constants and variables | `LoadConst`, `LoadInt`, `LoadLocal`, `StoreLocal`, `LoadArg` |
| Fields | `LoadField`, `StoreField`, `LoadStaticField`, `LoadFieldAddress` |
| Arrays | `LoadElement`, `StoreElement`, `NewArray`, `LoadArrayLength` |
| Arithmetic | `Add`, `Sub`, `Mul`, `Div`, `Negate`, `AddChecked` |
| Comparison | `Ceq`, `Clt`, `Cgt`, `CltUn`, `CgtUn` |
| Conversion | `Convert`, `ConvertChecked`, `Box`, `UnboxAny`, `CastClass`, `IsInst` |
| Calls | `Call`, `CallVirt`, `NewObj`, `Constrained` |
| Control flow | `Branch`, `BranchTrue`, `BranchFalse`, `Switch`, `Label`, `Leave` |
| Exceptions | `BeginTry`, `BeginCatch`, `BeginFinally`, `BeginFault`, `Throw`, `Rethrow` |
| Stack | `Dup`, `Pop`, `Ret` |

## Custom expressions

An expression with its own type, such as the loops in Hyperbee.Expressions, reduces to standard ones before lowering. HEC reduces it once and
uses the result for everything after that.

[Async and enumerable blocks](coroutines.html) reduce to a state machine. HEC compiles the body of that state machine through this same pipeline.
