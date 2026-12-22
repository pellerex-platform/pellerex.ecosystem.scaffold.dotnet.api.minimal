using System.Threading.Tasks;

namespace RepoUniquePascalIdentifier.Health
{
    /// <summary>
    /// The database check: whether this copy of the app reaches the database its connection
    /// string names. Pellerex's switch job asks it, at <see cref="DatabaseCheckExtensions.Address"/>,
    /// before it moves the app's traffic to this copy, on the app's other cloud (decided 22 Dec
    /// 2026, plan step 1420, the same in every API template). It reads without saving: one query,
    /// <c>SELECT 1</c>, within <see cref="DatabaseCheckService.TimeLimit"/>. It is not one of the
    /// health tests, and the health test never runs it, so a database that is down never restarts
    /// the app's copies or takes them out of traffic. Counterpart: <see cref="DatabaseCheckExtensions"/>,
    /// which answers it at its address.
    /// </summary>
    public interface IDatabaseCheckService
    {
        /// <summary>
        /// Asks the database once and answers in one of the words of
        /// <see cref="DatabaseCheckResponseViewModel"/>: <see cref="DatabaseCheckResponseViewModel.Reached"/>
        /// when the query answers in time; <see cref="DatabaseCheckResponseViewModel.NotReached"/>
        /// when it fails or runs out of time, or, without signing in, when the connection string
        /// names no server, database, user or password, with one Warning line in the app's log
        /// saying why, which names none of those and holds no connection string; and
        /// <see cref="DatabaseCheckResponseViewModel.None"/>, without asking anything, when the
        /// app has no connection string.
        /// </summary>
        Task<string> CheckDatabaseAsync();
    }
}
