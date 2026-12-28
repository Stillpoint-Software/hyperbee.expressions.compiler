# Hyperbee Expression Compiler

A high-performance, IR-based expression compiler for .NET. Drop-in replacement for `Expression.Compile()`
that compiles **10-46x as fast as the System compiler** and supports **all expression tree patterns**.

## Why Another Expression Compiler?

`Hyperbee.Expressions.Compiler` (HEC) was built to combine fast, low-allocation compilation with full support for the expression tree patterns handled by the standard expression compiler (SEC).

`FastExpressionCompiler` (FEC) sets a strong performance benchmark. HEC comes close to its compilation speed while covering expression tree and IL patterns that FEC does not support. 

Compared with SEC, HEC compiles significantly faster, and allocates less memory unless the expression makes closures.

That broader compatibility matters for [Hyperbee.Expressions](https://github.com/Stillpoint-Software/hyperbee.expressions), whose async/await and yield/return expressions compile with SEC, FEC and HEC. 

HEC also provides `CompileToMethod`, allowing expression trees to compile directly into a `MethodBuilder` on modern .NET.

The goal is fast compilation with **correct IL across all expression tree patterns**, including the patterns and compilation targets that `Hyperbee.Expressions` (which adds async/await expressions) needs.

## Performance

HEC compiles **10-46x as fast as the System compiler** (SEC). FEC compiles small expressions faster, and HEC compiles large ones faster. HEC also compiles the patterns that FEC refuses or gets wrong. See [What FEC does not support](#what-fec-does-not-support).

`BlockAsync` and `BlockEnumerable` are async/await and yield-return expression tree nodes from [Hyperbee.Expressions](https://github.com/Stillpoint-Software/hyperbee.expressions). All three compilers support them. HEC compiles them faster than SEC, and those that don't suspend run **14-23x as fast**.

A lambda invoked in place (`Expression.Invoke( lambda, args )`) is inlined at the call site, so it needs no second compilation and captures nothing. See [Invoked lambdas](https://stillpoint-software.github.io/hyperbee.expressions.compiler/performance.html#invoked-lambdas).

### Compilation Benchmarks

```
BenchmarkDotNet v0.15.8, Windows 11
Intel Core i9-9980HK CPU 2.40GHz, 1 CPU, 16 logical and 8 physical cores
.NET 11, X64 RyuJIT x86-64-v3
FastExpressionCompiler 6.0.0
```

| Expression | System | FEC | **HEC** | vs System |
|---|---:|---:|---:|---:|
| Simple | 42.80 us | 2.55 us | **2.88 us** | 14.9x as fast |
| Invoked | 44.13 us | 2.50 us | **3.69 us** | 12.0x as fast |
| Closure | 205.55 us | 7.35 us | **10.09 us** | 20.4x as fast |
| Shared closure | 317.90 us | -- | **16.76 us** | 19.0x as fast |
| TryCatch | 48.02 us | 3.14 us | **4.68 us** | 10.3x as fast |
| Complex | 167.24 us | 2.90 us | **3.61 us** | 46.3x as fast |
| Loop | 87.07 us | 3.67 us | **5.38 us** | 16.2x as fast |
| Switch | 73.62 us | 3.06 us | **4.43 us** | 16.6x as fast |
| Large | 4,552.87 us | 319.00 us | **147.41 us** | 30.9x as fast |

20 iterations, 8 warmup, one run. `--` means that the compiler gives a wrong answer for that expression. FEC gives each closure its own copy of a
variable, so two closures that share one don't see each other's changes.

- **Invoked** is a lambda that is called in place. It was called Closure in earlier versions of this table.
- **Closure** returns a lambda that captures a variable.
- **Large** has 200 conditions.

### Coroutines

Compiling:

| Expression | System | FEC | **HEC** | vs System |
|---|---:|---:|---:|---:|
| `BlockAsync` | 1,062.27 us | 616.87 us | **667.41 us** | 59% faster |
| `BlockAsync`, captures | 1,092.37 us | 644.04 us | **807.10 us** | 35% faster |
| `BlockEnumerable` | 765.40 us | 446.14 us | **356.95 us** | 2.1x as fast |
| `BlockEnumerable`, captures | 817.79 us | 460.27 us | **423.33 us** | 93% faster |

Running:

| Expression | System | FEC | **HEC** | vs System |
|---|---:|---:|---:|---:|
| `BlockAsync`, suspends 16 times | 5.27 us | 5.64 us | **5.28 us** | same |
| `BlockAsync` | 486.4 ns | 34.4 ns | **31.9 ns** | 15.2x as fast |
| `BlockAsync`, captures | 490.8 ns | 74.8 ns | **35.4 ns** | 13.9x as fast |
| `BlockEnumerable` | 481.0 ns | 23.1 ns | **20.7 ns** | 23.2x as fast |
| `BlockEnumerable`, captures | 480.6 ns | 62.7 ns | **24.8 ns** | 19.4x as fast |

### Closures

| A thousand times | System | FEC | **HEC** | vs System |
|---|---:|---:|---:|---:|
| Create x1000 | 367.41 us | 26.35 us | **21.08 us** | 17.4x as fast |
| Create shared pair x1000 | 719.91 us | -- | **45.75 us** | 15.7x as fast |
| Call the first x1000 | 1.74 us | 2.69 us | **2.10 us** | 21% slower |
| Call the last x1000 | 1.74 us | 2.74 us | **2.61 us** | 50% slower |

### What FEC does not support

To see what FEC 6.0.0 doesn't support, we ran the tests that this project adapted from .NET's own compiler with FEC
in its place, with its fallback to the System compiler turned off. HEC passes 24,053 and skips 37. With FEC:

| Result | Tests |
|---|---:|
| Passed | 11,882 |
| FEC refused the expression | 418 |
| FEC made invalid IL, which throws when it is called | 343 |
| Other failures, such as a wrong answer or a missing exception | 483 |

20 of the 196 test classes also crashed the process, so their other tests have no result. Examples:

- **Refused:** exception filters, and arithmetic on `decimal?`.
- **Invalid IL:** a collection initializer whose `Add` returns a value, and a rethrow inside a nested `try`.
- **Wrong answer:** `<` on `uint` and `ulong`, `ConvertChecked` from `ulong` to `long` (no overflow exception), and two
  closures that change the same variable.
- **Crash:** `OnesComplement` on `int?`.

### Allocation Profile

HEC allocates **23-56% less than SEC** to compile an expression without closures. With closures it allocates 4-23% more.
It allocates 1.8-3.8x as much as FEC. That is the cost of compiling only. None of the three allocates when a compiled
lambda without closures is called.

For work that compiles once and keeps the delegate, the difference is negligible. For work that compiles small
expressions again and again (dynamic LINQ providers, rule engines), prefer FEC when its patterns cover your use.

### Execution Benchmarks

All three compilers produce delegates that run at a similar speed. HEC and FEC cost a fraction of a nanosecond more per
call than SEC. That is the cost of reaching the delegate, not of the code inside it.

A thousand calls per operation. Measuring one call at a time does not work here: a body like `a + b` runs in less time
than the harness spends reaching it. So 1.86 us is 1.86 ns per call.

| Expression | System | FEC | **HEC** | vs System |
|---|---:|---:|---:|---:|
| Simple x1000 | 1.40 us | 1.63 us | **1.86 us** | 33% slower |
| TryCatch x1000 | 1.17 us | 1.62 us | **1.62 us** | 38% slower |
| Switch x1000 | 2.22 us | 2.66 us | **2.48 us** | 12% slower |

The difference in nanoseconds is what to read, not the percentage. The percentage depends on how much loop and
dispatch time is in all three numbers.

This section previously attributed the difference to JIT inlining decisions around `DynamicMethod`
boundaries. It was not that. Delegates over a static method with nothing bound have no target for
the slot `Delegate.Invoke` passes one in, so the runtime inserts a thunk that shifts every argument
down one on the way through. Every compiled delegate is now closed over its constants array, empty
when there is nothing to read, which is the shape the System compiler uses. See
[Execution Speed](https://stillpoint-software.github.io/hyperbee.expressions.compiler/performance.html#execution-speed).

### Compiler Comparison

|                        | System (`Expression.Compile`)            | FEC (`CompileFast`)                                       | Hyperbee (`HyperbeeCompiler.Compile`)    |
| ---------------------- | ---------------------------------------- | --------------------------------------------------------- | ---------------------------------------- |
| **Speed**              | Baseline (slowest)                       | Fastest for small expressions (14-58x as fast as System)  | Fast (10-46x as fast as System)          |
| **Allocations**        | Highest                                  | Lowest                                                    | Middle; closures allocate most           |
| **Correctness**        | Reference (always correct)               | Refuses or miscompiles some patterns                      | All patterns correct                     |
| **Architecture**       | Heavyweight runtime compilation pipeline | Single-pass IL emission                                   | Multi-pass IR pipeline with optimization |
| **Coroutines**         | Supported                                | Supported                                                 | Supported; the fastest to run            |
| **Exception handling** | Full support                             | Supported, some edge cases                                | Full support                             |
| **Closures**           | Full support                             | Each closure has its own copy of a variable               | Full support                             |
| **Approach**           | Mature, battle-tested                    | Speed-optimized, pragmatic                                | Correctness + speed balanced             |

**Summary**: Use FEC when its speed advantage matters and your expression patterns are in its comfort zone.
Use Hyperbee when you need correct compilation across all patterns with near-FEC performance.

## Getting Started

### Installation

```
dotnet add package Hyperbee.Expressions.Compiler
```

### Basic Usage

```csharp
using Hyperbee.Expressions.Compiler;

// Direct compilation - drop-in replacement for Expression.Compile()
var lambda = Expression.Lambda<Func<int, int, int>>(
    Expression.Add( a, b ), a, b );

var fn = HyperbeeCompiler.Compile( lambda );
var result = fn( 1, 2 ); // 3
```

### Extension Method

```csharp
using Hyperbee.Expressions.Compiler;

var fn = lambda.CompileHyperbee();
```

### Safe Compilation

```csharp
// Returns null instead of throwing on unsupported patterns
var fn = HyperbeeCompiler.TryCompile( lambda );

// Falls back to System compiler on failure
var fn = HyperbeeCompiler.CompileWithFallback( lambda );
```

### Compile to MethodBuilder

Emit the expression tree directly into a static `MethodBuilder` on a dynamic type - useful when building
assemblies with `AssemblyBuilder`/`TypeBuilder`, including a `PersistedAssemblyBuilder` that saves to a file.
Nested lambdas and async and enumerable blocks are supported. Constants that refer to objects in memory are
not; use `TryCompileToMethod` for a non-throwing variant.

```csharp
var ab = AssemblyBuilder.DefineDynamicAssembly( new AssemblyName( "MyAssembly" ), AssemblyBuilderAccess.Run );
var mb = ab.DefineDynamicModule( "MyModule" );
var tb = mb.DefineType( "MyType", TypeAttributes.Public | TypeAttributes.Class );
var method = tb.DefineMethod( "Add", MethodAttributes.Public | MethodAttributes.Static,
    typeof( int ), [typeof( int ), typeof( int )] );

var a = Expression.Parameter( typeof( int ), "a" );
var b = Expression.Parameter( typeof( int ), "b" );
HyperbeeCompiler.CompileToMethod( Expression.Lambda( Expression.Add( a, b ), a, b ), method );

var type = tb.CreateType();
var result = (int) type.GetMethod( "Add" )!.Invoke( null, [1, 2] )!; // 3
```

## Architecture

The compiler uses a four-stage pipeline:

```
                            LambdaExpression
                                    │
                                    ▼
┌───────────────────────────────────┴──────────────────────────────────┐
│ 1 · Lower                                          ExpressionLowerer │
├──────────────────────────────────────────────────────────────────────┤
│ Expression tree becomes a flat IR instruction stream (IROp).         │
└───────────────────────────────────┬──────────────────────────────────┘
                                    │
                                    ▼
┌───────────────────────────────────┴──────────────────────────────────┐
│ 2 · Transform                                    optimization passes │
├──────────────────────────────────────────────────────────────────────┤
│ StackSpillPass   empty the evaluation stack at exception boundaries  │
│ PeepholePass     nine local rewrites: load/store, box/unbox,         │
│                  dup/pop, branch fusion                              │
│ DeadCodePass     remove unreachable instructions                     │
│ IRValidator      structural correctness checks (debug builds)        │
└───────────────────────────────────┬──────────────────────────────────┘
                                    │
                                    ▼
┌───────────────────────────────────┴──────────────────────────────────┐
│ 3 · Map                                              constants array │
├──────────────────────────────────────────────────────────────────────┤
│ Non-embeddable constants (object refs, delegates, nested lambdas)    │
│ move to a captured array; operands become indices.                   │
└───────────────────────────────────┬──────────────────────────────────┘
                                    │
                                    ▼
┌───────────────────────────────────┴──────────────────────────────────┐
│ 4 · Emit                                              ILEmissionPass │
├──────────────────────────────────────────────────────────────────────┤
│ IR becomes CIL, emitted through ILGenerator into a DynamicMethod.    │
└───────────────────────────────────┬──────────────────────────────────┘
                                    │
                                    ▼
                                Delegate
```

### Optimization Passes

| Pass               | Purpose                                                                              |
| ------------------ | ------------------------------------------------------------------------------------ |
| **StackSpillPass** | Ensures stack is empty at exception handling boundaries (CLR requirement)            |
| **PeepholePass**   | Removes redundant load/store pairs, dead loads, identity box/unbox roundtrips        |
| **DeadCodePass**   | Eliminates unreachable instructions after unconditional control transfers            |
| **IRValidator**    | Structural validation - stack depth, label references, exception blocks (DEBUG only) |

## Target frameworks

`net11.0`, `net10.0`, `netstandard2.1`.

`net8.0` and `net9.0` both reached end of support on 2026-11-10 and are no longer
built directly. `netstandard2.1` takes their place.

## Credits

- [FastExpressionCompiler](https://github.com/dadhi/FastExpressionCompiler) by Maksim Volkau -
  the inspiration and benchmark target. FEC pioneered high-performance expression compilation
  and remains the fastest option available. :heart:
- [System.Linq.Expressions](https://learn.microsoft.com/en-us/dotnet/api/system.linq.expressions) -
  the reference implementation and correctness baseline.

## License

Licensed under the [MIT License](https://github.com/Stillpoint-Software/hyperbee.expressions.compiler/blob/main/LICENSE).
