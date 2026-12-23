using System.Linq.Expressions;
using Hyperbee.Expressions.Compiler.Tests.TestSupport;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using static System.Linq.Expressions.Expression;

namespace Hyperbee.Expressions.Compiler.Tests.Expressions;

[TestClass]
public class ConstMemberAndTypeAsTests
{
    // A const has no storage, so it can't be loaded like another static field

    [TestMethod]
    [DataRow( typeof( int ), "MaxValue", int.MaxValue )]
    [DataRow( typeof( long ), "MinValue", long.MinValue )]
    [DataRow( typeof( ulong ), "MaxValue", ulong.MaxValue )]
    [DataRow( typeof( byte ), "MaxValue", byte.MaxValue )]
    [DataRow( typeof( char ), "MaxValue", char.MaxValue )]
    [DataRow( typeof( float ), "Epsilon", float.Epsilon )]
    [DataRow( typeof( double ), "NaN", double.NaN )]
    [DataRow( typeof( DayOfWeek ), "Friday", DayOfWeek.Friday )]
    [DataRow( typeof( Consts ), "Text", "text" )]
    [DataRow( typeof( Consts ), "Nothing", null )]
    [DataRow( typeof( Consts ), "Large", Small.Large )]
    public void ConstMember_ShouldHaveItsValue( Type type, string name, object? expected )
    {
        foreach ( var compiler in new[] { CompilerType.System, CompilerType.Hyperbee } )
        {
            Assert.AreEqual( expected, Lambda<Func<object?>>( Convert( Field( null, type, name ), typeof( object ) ) ).Compile( compiler )(), compiler.ToString() );
        }
    }

    [TestMethod]
    public void ConstMember_ShouldWork_InALargerExpression()
    {
        var day = Parameter( typeof( DayOfWeek ) );
        var lambda = Lambda<Func<DayOfWeek, int>>(
            Condition( Equal( day, Field( null, typeof( DayOfWeek ), "Friday" ) ), Subtract( Field( null, typeof( int ), "MaxValue" ), Constant( 1 ) ), Constant( 0 ) ), day );

        var run = lambda.Compile( CompilerType.Hyperbee );

        Assert.AreEqual( int.MaxValue - 1, run( DayOfWeek.Friday ) );
        Assert.AreEqual( 0, run( DayOfWeek.Monday ) );
    }

    [TestMethod]
    [DataRow( 5 )]
    [DataRow( 5L )]
    [DataRow( "5" )]
    [DataRow( null )]
    public void TypeAs_ShouldUnbox_ToANullable( object? value )
    {
        var x = Parameter( typeof( object ) );

        Assert.AreEqual( value as int?, Lambda<Func<object?, int?>>( TypeAs( x, typeof( int? ) ), x ).Compile( CompilerType.Hyperbee )( value ) );
        Assert.AreEqual( value as long?, Lambda<Func<object?, long?>>( TypeAs( x, typeof( long? ) ), x ).Compile( CompilerType.Hyperbee )( value ) );
    }

    [TestMethod]
    public void TypeAs_ShouldUnbox_ToANullableStruct()
    {
        var x = Parameter( typeof( object ) );
        var run = Lambda<Func<object?, DateTime?>>( TypeAs( x, typeof( DateTime? ) ), x ).Compile( CompilerType.Hyperbee );
        var date = new DateTime( 2026, 12, 23 );

        Assert.AreEqual( date, run( date ) );
        Assert.IsNull( run( 5 ) );
    }

    [TestMethod]
    public void TypeAs_ShouldBox_AValue()
    {
        var x = Parameter( typeof( int ) );

        Assert.AreEqual( 5, Lambda<Func<int, IFormattable?>>( TypeAs( x, typeof( IFormattable ) ), x ).Compile( CompilerType.Hyperbee )( 5 ) );
        Assert.AreEqual( 5, Lambda<Func<int, int?>>( TypeAs( x, typeof( int? ) ), x ).Compile( CompilerType.Hyperbee )( 5 ) );
        Assert.IsNull( Lambda<Func<int, IDisposable?>>( TypeAs( x, typeof( IDisposable ) ), x ).Compile( CompilerType.Hyperbee )( 5 ) );
    }

    public enum Small : byte { Large = 200 }

    public static class Consts
    {
        public const string Text = "text";
        public const string? Nothing = null;
        public const Small Large = Small.Large;
    }
}
