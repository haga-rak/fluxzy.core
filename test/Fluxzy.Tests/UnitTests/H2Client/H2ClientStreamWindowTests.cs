// Copyright 2021 - Haga Rakotoharivelo - https://github.com/haga-rak

using Fluxzy.Clients.H2;
using Xunit;

namespace Fluxzy.Tests.UnitTests.H2Client
{
    public class H2ClientStreamWindowTests
    {
        [Fact]
        public void Keeps_The_Increments_Of_One_Stream_In_Order()
        {
            var window = new H2ClientStreamWindow();

            window.Observe(1, 10420225);
            window.Observe(1, 5);

            Assert.Equal(new[] { 10420225, 5 }, window.Increments.ToArray());
            Assert.False(window.Settled);
        }

        [Fact]
        public void Ignores_The_Other_Streams()
        {
            var window = new H2ClientStreamWindow();

            window.Observe(3, 12451840);
            window.Observe(5, 12451840);

            Assert.Equal(new[] { 12451840 }, window.Increments.ToArray());
        }

        [Fact]
        public void Ignores_What_Follows_The_Body_Of_A_Response()
        {
            var window = new H2ClientStreamWindow();

            window.Observe(1, 100);
            window.Settle();
            window.Observe(1, 200);

            Assert.Equal(new[] { 100 }, window.Increments.ToArray());
            Assert.True(window.Settled);
        }

        [Fact]
        public void A_Client_That_Sent_None_Has_None()
        {
            var window = new H2ClientStreamWindow();

            window.Settle();
            window.Observe(1, 200);

            Assert.True(window.Increments.IsEmpty);
        }

        [Theory]
        [InlineData(0, 100)]
        [InlineData(1, 0)]
        [InlineData(1, -1)]
        public void Ignores_What_Is_Not_An_Increment_Of_A_Stream(int stream, int increment)
        {
            var window = new H2ClientStreamWindow();

            window.Observe(stream, increment);

            Assert.True(window.Increments.IsEmpty);
        }

        [Fact]
        public void Keeps_No_More_Than_It_Holds()
        {
            var window = new H2ClientStreamWindow();

            for (var i = 0; i < H2ClientStreamWindow.MaxIncrementCount + 3; i++) {
                window.Observe(1, 1);
            }

            Assert.Equal(H2ClientStreamWindow.MaxIncrementCount, window.Increments.Length);
        }
    }
}
