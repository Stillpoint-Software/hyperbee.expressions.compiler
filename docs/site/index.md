---
layout: default
title: Home
nav_order: 1
---

# Hyperbee Expression Compiler

`Hyperbee.Expressions.Compiler` is a high-performance, IR-based compiler for .NET expression trees.
It is a drop-in replacement for `Expression.Compile()` that compiles 10-46x as fast in the
[published benchmarks](performance.md).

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
| [Comparison](comparison.md) | When to use HEC, FastExpressionCompiler or `Expression.Compile()` |
| [Overview](overview.md) | Architecture, compilation pipeline, optimization passes |
| [API Reference](api.md) | `HyperbeeCompiler`, `HyperbeeExpressionCompiler`, `CompileToMethod` |
| [Diagnostics](diagnostics.md) | IR capture, `CompilerDiagnostics`, `IRFormatter` |
| [Performance](performance.md) | Benchmarks vs System compiler and FastExpressionCompiler |

---

## Highlights

- Compiles **10-46x as fast** as the System compiler
- Compiles large expressions faster than FastExpressionCompiler (FEC), which is faster on small ones
- Runs coroutines that don't suspend **14-23x as fast** as the System compiler
- Supports all expression patterns -- including those FEC does not support
- Fully compatible with `AsyncBlockExpression` state machines via ambient context
- `IExpressionCompiler` interface for DI-friendly injection

Coroutines here means `BlockAsync` and `BlockEnumerable`, the async/await and yield-return
expression tree nodes from
[Hyperbee.Expressions](https://github.com/Stillpoint-Software/hyperbee.expressions), a separate
package. The compiler needs only `Hyperbee.Expressions.Abstractions`; add that package if you
want the nodes themselves.
