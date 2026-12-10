using Hookline.Application.Services;

namespace Hookline.Tests.Services
{
    public class DeliveryResultClassifierTests
    {
        [Theory]
        [InlineData(true, 200, DeliveryOutcome.Success)]
        [InlineData(true, 204, DeliveryOutcome.Success)]
        [InlineData(false, 500, DeliveryOutcome.Retry)]
        [InlineData(false, 503, DeliveryOutcome.Retry)]
        [InlineData(false, 599, DeliveryOutcome.Retry)]
        [InlineData(false, 400, DeliveryOutcome.PermanentFailure)]
        [InlineData(false, 404, DeliveryOutcome.PermanentFailure)]
        [InlineData(false, 499, DeliveryOutcome.PermanentFailure)]
        public void Classify_StatusCode_ReturnsExpectedOutcome(
            bool isSuccess,int statusCode, DeliveryOutcome expected)
        {
            //Arrange
            var result = (IsSuccess: isSuccess, StatusCode: (int?)statusCode, Error: "HttpError");

            //Act
            var actual = DeliveryResultClassifier.Classify(result);

            //Assert
            Assert.Equal(expected, actual);
        }

        [Fact]
        public void Classify_Timeout_ReturnsRetry()
        {
            var result = (IsSuccess: false, StatusCode: (int?)null,
                Error: "Timeout");

            var actual = DeliveryResultClassifier.Classify(result);

            Assert.Equal(DeliveryOutcome.Retry, actual);
        }

        [Fact]
        public void Classify_TimeoutInDifferentCase_ReturnsPermanentFailure()
        {
            var result = (IsSuccess: false, StatusCode: (int?)null, Error: "TimeOut");

            var actual = DeliveryResultClassifier.Classify(result);

            Assert.Equal(DeliveryOutcome.PermanentFailure, actual);
        }

        [Fact]
        public void Classify_NetworkErrorWithoutStatus_ReturnsPermanentFailure()
        {
            var result = (IsSuccess: false, StatusCode: (int?)null, Error:"Connection refused");

            var actual = DeliveryResultClassifier.Classify(result);

            Assert.Equal(DeliveryOutcome.PermanentFailure, actual);
        }

        [Fact]
        public void Classify_EmptyResult_ReturnsPermanentFailure()
        {
            var result = (IsSuccess: false, StatusCode: (int?)null, Error: (string?)null);

            var actual = DeliveryResultClassifier.Classify(result);

            Assert.Equal(DeliveryOutcome.PermanentFailure, actual);
        }
    }
}
