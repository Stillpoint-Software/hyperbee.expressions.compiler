using BenchmarkDotNet.Running;
using Hyperbee.Expressions.Compiler.Benchmarks;

Support.Verify();

BenchmarkSwitcher.FromAssembly( typeof(Program).Assembly ).Run( args );
