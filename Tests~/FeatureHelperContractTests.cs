using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using PermitCore;
using Xunit;

namespace PermitCore.Tests
{
    public class FeatureHelperContractTests
    {
        public static IEnumerable<object[]> Cases()
        {
            using var json = JsonDocument.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory,"test-vectors/http-contract.json")));
            foreach(var value in json.RootElement.GetProperty("featureCases").EnumerateArray()) yield return new object[] {value.GetRawText()};
        }
        [Theory, MemberData(nameof(Cases))]
        public void SharedFeatureLookup(string json)
        {
            using var document = JsonDocument.Parse(json);
            var value = document.RootElement;
            var result = new LicenseResult {Features = value.GetProperty("features").Deserialize<List<string>>()};
            Assert.Equal(value.GetProperty("expected").GetBoolean(),result.HasFeature(value.GetProperty("feature").GetString()));
        }
    }
}
