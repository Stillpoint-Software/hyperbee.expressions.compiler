---
layout: default
title: Performance
description: "Benchmarks of Hyperbee.Expressions.Compiler against Expression.Compile() and FastExpressionCompiler: a summary, and how they are measured."
nav_order: 7
---

# Performance

HEC compiles 10-46x as fast as the System compiler (SEC), and usually allocates less. These pages compare it with SEC and with
[FastExpressionCompiler](https://github.com/dadhi/FastExpressionCompiler) (FEC).

## Summary

| | HEC compared with System |
|:--|:--|
| Compile an expression | 10-46x as fast |
| Allocate while compiling, no closures | 23-56% less |
| Allocate while compiling, closures | 4-23% more |
| Create a closure | 6-7x as fast |
| Call a delegate | 0.3-0.5 ns slower |
| Run a coroutine that doesn't suspend | 14-23x as fast |

### Compilation

HEC and FEC are both many times as fast as SEC. FEC is 0.3-2.7 us ahead on small expressions, and HEC is 2.2x as fast on a large one.
See [Compilation](performance/compilation.html).

### Execution

The delegates of all three compilers run at nearly the same speed, and calling one allocates nothing.
See [Execution](performance/execution.html).

### Coroutines

HEC runs `BlockAsync` and `BlockEnumerable` fastest when they don't suspend. See [Coroutine Performance](performance/coroutines.html).

## How the benchmarks run

### Environment

| | |
|:--|:--|
| Benchmark tool | BenchmarkDotNet 0.15.8 |
| Processor | Intel Core i9-9980HK |
| Operating system | Windows 11 |
| Runtime | .NET 11 |
| FastExpressionCompiler | 6.0.0 |

Each table names its number of iterations.

### Reading the tables

- **All times in a table come from one run.** Absolute times differ between computers and between runs, so compare the numbers within a table.
- **`--` means that the compiler gives a wrong answer** for that expression. FEC gives each closure its own copy of a variable, so two closures
  that share one don't see each other's changes.
- **Every answer is checked.** Before a run, the benchmarks check the result of each compiler for each expression, and that a compiler marked
  `--` still gets it wrong.

### Run them yourself

```bash
cd test/Hyperbee.Expressions.Compiler.Benchmarks
dotnet run -c Release -f net10.0 -- --filter "*CompilationBenchmarks*"
```

This runs the benchmarks on both .NET 10 and .NET 11, and needs the .NET 11 SDK.
