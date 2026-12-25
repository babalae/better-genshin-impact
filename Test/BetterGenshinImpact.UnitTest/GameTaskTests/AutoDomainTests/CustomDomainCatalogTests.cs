using BetterGenshinImpact.GameTask.AutoDomain;

namespace BetterGenshinImpact.UnitTest.GameTaskTests.AutoDomainTests
{
    /// <summary>
    /// 自定义秘境名称的规范化、查找与校验。
    /// </summary>
    public class CustomDomainCatalogTests
    {
        [Theory]
        [InlineData(" 仲夏 庭园 ", "仲夏庭园")]
        [InlineData("影蚀的\t遗伤", "影蚀的遗伤")]
        [InlineData(null, "")]
        public void Normalize_ShouldRemoveAllWhitespace(string? input, string expected)
        {
            Assert.Equal(expected, CustomDomainCatalog.Normalize(input));
        }

        [Fact]
        public void Validate_ShouldRejectDuplicateIgnoringWhitespace()
        {
            var existing = new[] { new CustomDomainEntry { Type = CustomDomainTypes.Blessing, Name = "影蚀的遗伤" } };

            Assert.NotNull(CustomDomainCatalog.Validate(CustomDomainTypes.Blessing, "影蚀 的遗伤", existing));
            Assert.Null(CustomDomainCatalog.Validate(CustomDomainTypes.Blessing, "逆悬的冰河", existing));
        }

        [Theory]
        [InlineData(null, "逆悬的冰河")]
        [InlineData("UnknownDomain", "逆悬的冰河")]
        [InlineData(CustomDomainTypes.Blessing, "   ")]
        public void Validate_ShouldRejectInvalidTypeOrEmptyName(string? type, string name)
        {
            Assert.NotNull(CustomDomainCatalog.Validate(type, name, []));
        }

        [Fact]
        public void Find_ShouldMatchFullName()
        {
            var entry = new CustomDomainEntry { Type = CustomDomainTypes.Forgery, Name = "逆悬的冰河" };

            Assert.Same(entry, CustomDomainCatalog.Find([entry], "逆悬的冰河"));
            Assert.Null(CustomDomainCatalog.Find([entry], "逆悬"));
            Assert.Null(CustomDomainCatalog.Find([entry], null));
        }
    }
}
