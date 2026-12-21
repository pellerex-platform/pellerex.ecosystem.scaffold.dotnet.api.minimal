namespace RepoUniquePascalIdentifier
{
    /// <summary>
    /// The answer of the database check (<see cref="Health.IDatabaseCheckService"/>): whether the
    /// app reaches its database, in one word and nothing else. Its words are the same in every API
    /// template, since Pellerex's switch job reads them (decided 22 Dec 2026, plan step 1420).
    /// </summary>
    public class DatabaseCheckResponseViewModel
    {
        /// <summary>
        /// The query answered in time.
        /// </summary>
        public const string Reached = "reached";

        /// <summary>
        /// The query failed or ran out of time.
        /// </summary>
        public const string NotReached = "not-reached";

        /// <summary>
        /// The app has no connection string, so it has no database to reach.
        /// </summary>
        public const string None = "none";

        /// <summary>
        /// One of <see cref="Reached"/>, <see cref="NotReached"/> and <see cref="None"/>.
        /// </summary>
        public string Database { get; set; }
    }
}
