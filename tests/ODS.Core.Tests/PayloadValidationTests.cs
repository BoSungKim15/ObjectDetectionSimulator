using ODS.Core.Protocol;
using Xunit;

namespace ODS.Core.Tests;

public class PayloadValidationTests
{
    [Theory]
    [InlineData(0.93, 0.12, 0.20, 0.18, 0.55, true)]
    [InlineData(0.0, 0.0, 0.0, 1.0, 1.0, true)]     // 경계값: 화면 전체
    [InlineData(1.0, 0.7, 0.7, 0.3, 0.3, true)]     // 0.7 + 0.3 부동소수 오차 허용
    [InlineData(1.2, 0.1, 0.1, 0.1, 0.1, false)]    // confidence > 1
    [InlineData(-0.1, 0.1, 0.1, 0.1, 0.1, false)]   // confidence < 0
    [InlineData(0.9, -0.1, 0.1, 0.1, 0.1, false)]   // x < 0
    [InlineData(0.9, 0.95, 0.1, 0.1, 0.1, false)]   // x + w > 1
    [InlineData(0.9, 0.1, 0.1, 0.0, 0.1, false)]    // w = 0
    [InlineData(0.9, 0.1, 0.95, 0.1, 0.1, false)]   // y + h > 1
    public void DetectedObject_IsValid(double confidence, double x, double y, double w, double h, bool expected)
    {
        var obj = new DetectedObject(1, "person", confidence, new BoundingBox(x, y, w, h));

        Assert.Equal(expected, obj.IsValid());
    }

    [Fact]
    public void DetectedObject_NaNConfidence_IsInvalid()
    {
        var obj = new DetectedObject(1, "person", double.NaN, new BoundingBox(0.1, 0.1, 0.1, 0.1));

        Assert.False(obj.IsValid());
    }

    [Fact]
    public void DetectedObject_EmptyClass_IsInvalid()
    {
        var obj = new DetectedObject(1, " ", 0.5, new BoundingBox(0.1, 0.1, 0.1, 0.1));

        Assert.False(obj.IsValid());
    }

    [Theory]
    [InlineData(0.5, 10, null)]
    [InlineData(0.5, 0, ErrorCodes.InvalidFps)]
    [InlineData(0.5, 31, ErrorCodes.InvalidFps)]
    [InlineData(-0.1, 10, ErrorCodes.InvalidThreshold)]
    [InlineData(1.5, 10, ErrorCodes.InvalidThreshold)]
    public void Config_Validate_ChecksRanges(double threshold, int fps, string? expected)
    {
        var config = new ConfigPayload(threshold, ["person"], fps);

        Assert.Equal(expected, config.Validate());
    }

    [Fact]
    public void Config_Validate_UnknownClass()
    {
        var config = new ConfigPayload(0.5, ["person", "car"], 10);

        Assert.Equal(ErrorCodes.UnknownClass, config.Validate(["person", "ball"]));
        Assert.Null(config.Validate(["person", "ball", "car"]));
    }
}
