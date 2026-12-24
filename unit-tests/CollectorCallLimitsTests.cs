using System.Text;
using System.Threading.Tasks;
using RepoUniquePascalIdentifier.Configuration;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace RepoUniquePascalIdentifier.UnitTests
{
    /// <summary>
    /// How <see cref="CollectorCallLimits"/> cuts a value that is too long for the node collector:
    /// at a number of bytes as sent, never inside a character, with a mark at the end.
    /// </summary>
    public class CollectorCallLimitsTests
    {
        // A limit small enough to read the results by eye: five characters beside the mark.
        private const int TenBytes = 10;

        [Test]
        [Arguments("", "")]
        [Arguments("0123456789", "0123456789")]
        [Arguments("01234567890", "01234[cut]")]
        [Arguments("ééééé", "ééééé")]
        [Arguments("éééééé", "éé[cut]")]
        [Arguments("0123😀😀", "0123[cut]")]
        [Arguments("0😀😀😀", "0😀[cut]")]
        public async Task Text_IsCutBetweenTwoCharactersAndEndsInTheMark_OnlyWhenItsBytesPassTheLimit(string text, string expected)
        {
            await Assert.That(CollectorCallLimits.Cut(text, TenBytes)).IsEqualTo(expected);
        }

        // Half of a character has no UTF-8 of its own. It is sent as the replacement character,
        // which takes three bytes, and is counted as that.
        [Test]
        public async Task Text_StaysWithinTheLimit_WhenItHoldsHalfOfACharacter()
        {
            var cut = CollectorCallLimits.Cut("01\ud800234567", TenBytes);

            await Assert.That(Encoding.UTF8.GetString(Encoding.UTF8.GetBytes(cut))).IsEqualTo("01\ufffd[cut]");
            await Assert.That(Encoding.UTF8.GetByteCount(cut)).IsEqualTo(TenBytes);
        }

        [Test]
        [Arguments("exception.stacktrace", 32_768)]
        [Arguments("exception.message", 4_096)]
        [Arguments("RequestPath", 4_096)]
        public async Task Attribute_IsCutAtTheLimitOfItsName_WhenItIsATextThatIsTooLong(string name, int expectedBytes)
        {
            var cut = (string)CollectorCallLimits.CutAttribute(name, new string('a', 40_000));

            await Assert.That(Encoding.UTF8.GetByteCount(cut)).IsEqualTo(expectedBytes);
        }

        [Test]
        public async Task Attribute_StaysAsItIs_WhenItIsANumberOrAbsent()
        {
            await Assert.That(CollectorCallLimits.CutAttribute("StatusCode", 200)).IsEqualTo(200);
            await Assert.That(CollectorCallLimits.CutAttribute("StatusCode", null)).IsNull();
        }
    }
}
