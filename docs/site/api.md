---
layout: default
title: API Reference
description: "Reference for HyperbeeCompiler: Compile, TryCompile, CompileWithFallback, CompileToMethod, UseAsDefault, and dependency injection."
nav_order: 4
---

# API Reference

All types are in the `Hyperbee.Expressions.Compiler` namespace, except `CompilerDiagnostics`.

| Type | Purpose |
|:-----|:--------|
| [`HyperbeeCompiler`](#compile-to-a-delegate) | Static methods for everything the compiler does |
| [`HyperbeeCompilerExtensions`](#hyperbeecompilerextensions) | `lambda.CompileHyperbee()` |
| [`HyperbeeExpressionCompiler`](#hyperbeeexpressioncompiler) | `IExpressionCompiler` for dependency injection |
| [`HyperbeeCoroutineDelegateBuilder`](#hyperbeecoroutinedelegatebuilder) | Compiles the bodies of async and enumerable blocks |
| [`CompilerDiagnostics`](diagnostics.html) | Prints the instructions of a compiled tree |

All methods can be called from several threads at once.

## Compile to a delegate

These are methods of `HyperbeeCompiler`.

### Compile

```csharp
static TDelegate Compile<TDelegate>( Expression<TDelegate> lambda, CompilerDiagnostics? diagnostics = null )
    where TDelegate : Delegate

static Delegate Compile( LambdaExpression lambda, CompilerDiagnostics? diagnostics = null )
```

Compiles the tree and returns a delegate. Throws when it can't compile the tree. Pass [`diagnostics`](diagnostics.html) to see the compiled
instructions.

### TryCompile

```csharp
static TDelegate? TryCompile<TDelegate>( Expression<TDelegate> lambda ) where TDelegate : Delegate

static Delegate? TryCompile( LambdaExpression lambda )
```

Does the same as `Compile`, but returns `null` instead of throwing.

### CompileWithFallback

```csharp
static TDelegate CompileWithFallback<TDelegate>( Expression<TDelegate> lambda ) where TDelegate : Delegate

static Delegate CompileWithFallback( LambdaExpression lambda )
```

Does the same as `Compile`, but uses `lambda.Compile()` when HEC can't compile the tree.

## Compile to a method

These are methods of `HyperbeeCompiler`. [Compile to a Method](compile-to-method.html) has examples, and lists what a tree can contain.

### CompileToMethod

```csharp
static void CompileToMethod( LambdaExpression lambda, MethodBuilder method )

static bool TryCompileToMethod( LambdaExpression lambda, MethodBuilder method )
```

Writes the tree into a `static` method whose signature matches the lambda.

| Exception | When |
|:----------|:-----|
| `ArgumentException` | The method is not `static` |
| `NotSupportedException` | The tree refers to an object in memory, or has a `Dynamic` expression |

`TryCompileToMethod` returns `false` instead of throwing.

### CompileToInstanceMethod

```csharp
static void CompileToInstanceMethod( LambdaExpression lambda, MethodBuilder method )

static bool TryCompileToInstanceMethod( LambdaExpression lambda, MethodBuilder method )
```

Does the same without the check for `static`. In an instance method, the first parameter of the lambda is `this`. In a method of a value type,
that is a reference to the value.

```csharp
static object[] CompileToInstanceMethod(
    IReadOnlyList<ParameterExpression> parameters,
    Expression body,
    Type returnType,
    MethodBuilder method,
    FieldInfo constantsField )
```

This overload also accepts constants that are objects in memory. It returns them in an array. Store the array in `constantsField` before the
method runs.

## Default for coroutine bodies

These are methods of `HyperbeeCompiler`. See [Async and Enumerable Blocks](coroutines.html#choose-what-compiles-the-body) for when you need them.

### UseAsDefault

```csharp
static ICoroutineDelegateBuilder? UseAsDefault()
```

Makes HEC compile the body of every async and enumerable block in the process, whichever compiler compiles the lambda around it. Returns the
previous default.

### ClearDefault

```csharp
static ICoroutineDelegateBuilder? ClearDefault()
```

Goes back to the System compiler for those bodies. Returns the previous default.

## Related types

### HyperbeeCompilerExtensions

```csharp
static TDelegate CompileHyperbee<TDelegate>( this Expression<TDelegate> expression )
    where TDelegate : Delegate
```

Calls `HyperbeeCompiler.Compile`.

### HyperbeeExpressionCompiler

```csharp
public sealed class HyperbeeExpressionCompiler : IExpressionCompiler
{
    public static readonly IExpressionCompiler Instance;

    public TDelegate Compile<TDelegate>( Expression<TDelegate> lambda ) where TDelegate : Delegate;
    public Delegate Compile( LambdaExpression lambda );

    public TDelegate? TryCompile<TDelegate>( Expression<TDelegate> lambda ) where TDelegate : Delegate;
    public Delegate? TryCompile( LambdaExpression lambda );

    public static ICoroutineDelegateBuilder? UseAsDefault();
}
```

Implements `IExpressionCompiler`, so that a class can take a compiler as a dependency. Register `Instance`, because the constructor is private.
See [Use dependency injection](getting-started.html#use-dependency-injection).

### HyperbeeCoroutineDelegateBuilder

```csharp
public sealed class HyperbeeCoroutineDelegateBuilder : ICoroutineDelegateBuilder, ICoroutineMethodBuilder
{
    public static readonly ICoroutineDelegateBuilder Instance;
}
```

Pass `Instance` to `CoroutineBuilderContext.SetScope` to use HEC for the blocks in [part of your code](coroutines.html#for-part-of-your-code).
