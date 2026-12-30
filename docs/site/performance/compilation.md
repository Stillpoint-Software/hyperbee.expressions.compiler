---
layout: default
title: Compilation
description: "Compile time and allocation of Hyperbee.Expressions.Compiler, Expression.Compile() and FastExpressionCompiler for nine expressions, and the cost of creating closures."
parent: Performance
nav_order: 1
---

# Compilation Performance

These tables show the cost of one `Compile` call. 20 iterations, 8 warmup. See [how the benchmarks run](../performance.html#how-the-benchmarks-run).

## Compile time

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

### Small expressions

FEC is 0.3-2.7 us faster than HEC. FEC emits IL while it walks the tree. HEC first turns the tree into its own instructions, improves those
in [three passes](../overview/passes.html), and then emits IL.

### Large expressions

HEC compiles the expression with 200 conditions 2.2x as fast as FEC, and 31x as fast as SEC.

### The expressions

| Name | What it is |
|:-----|:-----------|
| Simple | `( a, b ) => a + b` |
| Invoked | A lambda that is called in place with `Expression.Invoke` |
| Closure | Returns a lambda that captures a parameter |
| Shared closure | Returns two lambdas that capture the same variable, one of which changes it |
| TryCatch | An assignment in a `try` with a `catch` |
| Complex | A type test, a cast and a method call in a conditional |
| Loop | Adds the numbers from 1 to `n` |
| Switch | A `switch` with three cases and a default |
| Large | A sum of 200 conditionals |

## Allocation

Memory allocated by one `Compile` call:

| Expression | System | FEC | **HEC** | vs System |
|---|---:|---:|---:|---:|
| Simple | 4,335 B | 912 B | **1,910 B** | 56% less |
| Invoked | 5,624 B | 903 B | **2,615 B** | 54% less |
| Closure | 8,703 B | 3,068 B | **9,008 B** | 4% more |
| Shared closure | 13,167 B | -- | **16,200 B** | 23% more |
| TryCatch | 5,853 B | 1,526 B | **4,152 B** | 29% less |
| Complex | 4,749 B | 1,398 B | **2,447 B** | 48% less |
| Loop | 6,678 B | 1,118 B | **3,942 B** | 41% less |
| Switch | 6,264 B | 1,311 B | **3,896 B** | 38% less |
| Large | 149,889 B | 29,838 B | **114,672 B** | 23% less |

HEC allocates less than SEC unless the expression creates closures. FEC allocates the least.

## Creating closures

A lambda that is used as a value, such as one that is returned or stored, becomes a new delegate each time the code around it runs. This table
shows the time to create a thousand of them from a delegate that is already compiled.

| A thousand times | System | FEC | **HEC** | vs System |
|---|---:|---:|---:|---:|
| Create x1000 | 377.86 us | 27.04 us | **54.56 us** | 6.9x as fast |
| Create shared pair x1000 | 748.57 us | -- | **116.71 us** | 6.4x as fast |

HEC compiles the lambda once and copies its delegate for each closure. See [Delegates and Closures](../overview/delegates.html#closures).
