---
layout: default
title: Home
nav_order: 1
---

# Hyperbee Expression Compiler

`Hyperbee.Expressions.Compiler` is a high-performance, IR-based compiler for .NET expression trees.
It is a drop-in replacement for `Expression.Compile()` that emits IL directly, bypassing the System
expression interpreter.

---

## Installation

```
dotnet add package Hyperbee.Expressions.Compiler
```

## Quick Start

```csharp
using Hyperbee.Expressions.Compiler;

// Direct replacement for lambda.Compile()
var fn = HyperbeeCompiler.Compile( lambda );

// Or use the IExpressionCompiler interface for DI
services.AddSingleton<IExpressionCompiler>( HyperbeeExpressionCompiler.Instance );
```

---

## Topics

| Topic | Description |
|-------|-------------|
| [Overview](overview.md) | Architecture, compilation pipeline, optimization passes |
| [API Reference](api.md) | `HyperbeeCompiler`, `HyperbeeExpressionCompiler`, `CompileToMethod` |
| [Diagnostics](diagnostics.md) | IR capture, `CompilerDiagnostics`, `IRFormatter` |
| [Performance](performance.md) | Benchmarks vs System compiler and FastExpressionCompiler |

---

## Highlights

- Compiles **10-46x as fast** as the System compiler
- Compiles small expressions 13-49% slower than FastExpressionCompiler (FEC), and a large one 2.2x as fast
- Runs coroutines that don't suspend **14-23x as fast** as the System compiler
- Supports all expression patterns -- including those FEC does not support
- Fully compatible with `AsyncBlockExpression` state machines via ambient context
- `IExpressionCompiler` interface for DI-friendly injection

Coroutines here means `BlockAsync` and `BlockEnumerable`, the async/await and yield-return
expression tree nodes from
[Hyperbee.Expressions](https://github.com/Stillpoint-Software/hyperbee.expressions), a separate
package. The compiler needs only `Hyperbee.Expressions.Abstractions`; add that package if you
want the nodes themselves.
