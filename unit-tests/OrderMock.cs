using System;
using System.Collections.Generic;

namespace RepoUniquePascalIdentifier.UnitTests
{
    /// <summary>
    /// The order <see cref="OrderRouteMock"/> takes: a request body with an object, a list and a
    /// dictionary inside it. An order can belong to another one, so a test can nest a body as deep
    /// as it likes.
    /// </summary>
    public class OrderMock
    {
        public string Reference { get; set; }
        public string Note { get; set; }
        public bool GiftWrapped { get; set; }
        public int DiscountPercent { get; set; }
        public DateTime PlacedAt { get; set; }
        public OrderMock PartOf { get; set; }
        public List<OrderMock> Replacements { get; set; }
        public Dictionary<string, int> Quantities { get; set; }
    }
}
