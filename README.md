# Hyperbee Expression Compiler

`Hyperbee.Expressions.Compiler` (HEC) is a fast compiler for .NET expression trees (`System.Linq.Expressions`).
It is a drop-in replacement for `Expression.Compile()` that compiles **10-46x as fast** as the System compiler in the
[benchmarks below](#performance).

The speed doesn't cost correctness. HEC runs .NET's own expression compiler tests on every pull request, and
[passes every one that applies to it](#correctness). It also emits trees with nested lambdas and closures into a
`MethodBuilder` on modern .NET.

```
dotnet add package Hyperbee.Expressions.Compiler
```

```csharp
using System.Linq.Expressions;
using Hyperbee.Expressions.Compiler;

var a = Expression.Parameter( typeof( int ), "a" );
var b = Expression.Parameter( typeof( int ), "b" );
var lambda = Expression.Lambda<Func<int, int, int>>( Expression.Add( a, b ), a, b );

var add = HyperbeeCompiler.Compile( lambda ); // instead of lambda.Compile()
var sum = add( 1, 2 ); // 3
```

Targets `net11.0`, `net10.0` and `netstandard2.1`. MIT licensed.

## When to use it

**Use HEC when:**

- Speed and correctness across all expression tree combinations matter.
- `Expression.Compile()` is a measurable cost, such as in rule engines, mappers, serializers or dynamic queries.
- You need to emit trees with nested lambdas into a `MethodBuilder`. Modern .NET has no `CompileToMethod` for expression trees.
- You run `BlockAsync` or `BlockEnumerable`, the async/await and yield-return expression nodes from
  [Hyperbee.Expressions](https://github.com/Stillpoint-Software/hyperbee.expressions). All three compilers support them, and HEC's run fastest.

**Use something else when:**

- **Your trees are small, and every microsecond or kilobyte of compile cost counts.**
  [FastExpressionCompiler](https://github.com/dadhi/FastExpressionCompiler) (FEC) compiles the small expressions in our benchmarks
  0.3-2.7 us faster than HEC and allocates 1-6 KB less. Check that it handles your trees.
- **You compile a few lambdas once and cache them.** `Expression.Compile()` needs no extra package, and its delegates run a fraction of a nanosecond faster per call.
- **You target Native AOT.** HEC generates IL at runtime. `Expression.Compile()` can interpret the tree instead.

## Compared with other compilers

HEC and FEC are both many times as fast as the System compiler. They differ by a few microseconds on small expressions,
where FEC is ahead, and HEC is more than twice as fast on the large one. The bigger difference is [correctness](#correctness).

|                                      | System (`Compile`) | FEC 6.0.0 (`CompileFast`)          | HEC (`HyperbeeCompiler.Compile`)   |
| ------------------------------------ | ------------------ | ---------------------------------- | ---------------------------------- |
| **Compile speed**                    | Baseline           | 14-58x as fast                     | 10-46x as fast                     |
| **Large expression (200 conditions)** | 4,553 us          | 319 us                             | 147 us                             |
| **Allocation per compile**           | Highest without closures | Lowest                       | Low                                |
| **`BlockAsync` / `BlockEnumerable`** | Supported          | Supported                          | Supported, fastest without suspension |
| **Emit into a `MethodBuilder`**      | No                 | Without nested lambdas             | Yes, with nested lambdas           |

### Correctness

We run 24,090 test cases from [.NET's own expression compiler tests](https://github.com/dotnet/runtime/tree/83d6db9706cf44e29cf650e0c08e571d9fe7a773/src/libraries/System.Linq.Expressions/tests)
against HEC. On .NET 11, 29 of them don't apply to HEC, and **HEC passes all of the other 24,061**.

| .NET 11                                         | HEC        | FEC 6.0.0 |
| ----------------------------------------------- | ---------: | --------: |
| **Passed**                                      | **24,061** | 19,200    |
| Declined the expression                         | 0          | 1,575     |
| Wrong result, or a missing or wrong exception   | 0          | 1,234     |
| Invalid program                                 | 0          | 433       |
| Ended or hung the process                       | 0          | 1,619     |

Many of the FEC cases share a cause, because one test often repeats an expression over many types. FEC ran with its fallback
turned off. With the fallback on, which is its default, the System compiler takes the trees that FEC declines, and 20,714 pass.

The 29 cases that we skip are not expressions that HEC fails to compile:

- **17** compare the exact IL text that the System compiler writes. HEC writes its own IL.
- **8** expect the System compiler to fail, on a static member in an initializer or a `try` inside an exception filter. HEC compiles and runs these.
- **3** fail with the System compiler too, and are recorded as .NET issues.
- **1** expects a lambda with 65,535 parameters to be refused when it is compiled. HEC refuses it when it is called.

On .NET 10 we skip 6 more, because they use a type that .NET 10 doesn't make public. Each reason is recorded in
[`AcceptedDifferences.cs`](https://github.com/Stillpoint-Software/hyperbee.expressions.compiler/blob/main/test/Hyperbee.Expressions.Compiler.Tests.Microsoft/Support/AcceptedDifferences.cs).

### Examples

When FEC declines a tree, `CompileFast()` falls back to the System compiler by default. The result is correct, without the speedup.
In the other cases below, no fallback happens.

| Expression                                       | System and HEC            | FEC 6.0.0                       |
| ------------------------------------------------ | ------------------------- | ------------------------------- |
| Catch filter                                     | Compiles                  | Declines                        |
| `Not( bool? )`, `Negate( int? )`                 | Compiles                  | Declines                        |
| `0u < uint.MaxValue`                             | `true`                    | `false`                         |
| `NegateChecked( int.MinValue )`                  | Throws `OverflowException` | Returns `int.MinValue`         |
| `ConvertChecked( uint.MaxValue, typeof( int ) )` | Throws `OverflowException` | Returns `-1`                   |
| `ListInit` on a `HashSet<int>`                   | Compiles and runs         | Throws `InvalidProgramException` |

These were checked on .NET 10 and .NET 11 on 2026-12-27. The [comparison page](https://stillpoint-software.github.io/hyperbee.expressions.compiler/comparison.html) has the full list and code to reproduce it.

## Usage

### Extension method

```csharp
var fn = lambda.CompileHyperbee();
```

### Fallback

```csharp
// Returns null instead of throwing when compilation fails
var fn = HyperbeeCompiler.TryCompile( lambda );

// Uses the System compiler when compilation fails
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

## Performance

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

HEC and FEC are 0.3-2.7 us apart on the small expressions, with FEC ahead. HEC compiles the large one 2.2x as fast as FEC.

For expressions without closures, HEC allocates 23-56% less than System. With closures it allocates 4-23% more. FEC allocates least.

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

See [Performance](https://stillpoint-software.github.io/hyperbee.expressions.compiler/performance.html) for closures, execution speed, allocation tables and method.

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
│ PeepholePass     local rewrites: load/store, box/unbox,              │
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

## Documentation

- [Getting started](https://stillpoint-software.github.io/hyperbee.expressions.compiler/getting-started.html)
- [Comparison with FEC and the System compiler](https://stillpoint-software.github.io/hyperbee.expressions.compiler/comparison.html)
- [API reference](https://stillpoint-software.github.io/hyperbee.expressions.compiler/api.html)
- [Performance](https://stillpoint-software.github.io/hyperbee.expressions.compiler/performance.html)
- [Compile to a method](https://stillpoint-software.github.io/hyperbee.expressions.compiler/compile-to-method.html)
- [Async and enumerable blocks](https://stillpoint-software.github.io/hyperbee.expressions.compiler/coroutines.html)
- [How it works](https://stillpoint-software.github.io/hyperbee.expressions.compiler/overview.html)
- [Diagnostics](https://stillpoint-software.github.io/hyperbee.expressions.compiler/diagnostics.html)
- [`llms.txt`](https://stillpoint-software.github.io/hyperbee.expressions.compiler/llms.txt), an index of these pages for AI tools

## Credits

- [FastExpressionCompiler](https://github.com/dadhi/FastExpressionCompiler) by Maksim Volkau -
  the inspiration and benchmark target. FEC pioneered high-performance expression compilation
  for .NET. :heart:
- [System.Linq.Expressions](https://learn.microsoft.com/en-us/dotnet/api/system.linq.expressions) -
  the reference implementation and correctness baseline.

## License

Licensed under the [MIT License](https://github.com/Stillpoint-Software/hyperbee.expressions.compiler/blob/main/LICENSE).
