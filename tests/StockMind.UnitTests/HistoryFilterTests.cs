using StockMind.Application.Common;
using Xunit;

namespace StockMind.UnitTests;

public sealed class HistoryFilterTests
{
    [Fact]
    public void SameDayUsesTheWholePeruDayWithAnExclusiveUpperBoundary()
    {
        var filter = new HistoryFilter(From: new(2026,11,11),To: new(2026,11,11));
        filter.Validate();
        Assert.Equal(new DateTime(2026,11,11,5,0,0,DateTimeKind.Utc),filter.FromUtc);
        Assert.Equal(new DateTime(2026,11,12,5,0,0,DateTimeKind.Utc),filter.UntilUtc);
        Assert.Equal(TimeSpan.FromHours(24),filter.UntilUtc-filter.FromUtc);
    }

    [Fact]
    public void ReversedDatesAreRejectedInsteadOfReturningUnfilteredHistory()
    {
        Assert.Throws<ArgumentException>(()=>new HistoryFilter(From:new(2026,11,12),To:new(2026,11,11)).Validate());
    }

    [Fact]
    public void OpenDateRangesStayOpen()
    {
        Assert.Null(new HistoryFilter(To:new(2026,11,11)).FromUtc);
        Assert.Null(new HistoryFilter(From:new(2026,11,11)).UntilUtc);
    }

    [Fact]
    public void StateMustBelongToTheRequestedModule()
    {
        new HistoryFilter(State:"Approved").Validate("Pending","Approved","Received","Rejected");
        Assert.Throws<ArgumentException>(()=>new HistoryFilter(State:"Approved").Validate("Entrada","Salida","Ajuste"));
    }

    [Fact]
    public void OversizedSearchIsRejectedBeforeDatabaseAccess()
    {
        Assert.Throws<ArgumentException>(()=>new HistoryFilter(Search:new string('a',101)).Validate());
        Assert.Throws<ArgumentException>(()=>new HistoryFilter(ProductId:new string('a',101)).Validate());
    }
}
