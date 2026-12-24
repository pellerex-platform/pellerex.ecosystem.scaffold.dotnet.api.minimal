using System;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;

namespace RepoUniquePascalIdentifier.UnitTests
{
    /// <summary>
    /// A stand-in step ahead of every step of the app, added only to the apps
    /// <see cref="NodeCollectorLineTests"/> starts, so what is written before the route of a call
    /// is known, and while any call is being answered, a health call included, can be read.
    /// </summary>
    public sealed class FirstStepMock : IStartupFilter
    {
        private readonly Func<Task> beforeRouting;
        private readonly Func<Task> whileAnswering;

        public FirstStepMock(Func<Task> beforeRouting, Func<Task> whileAnswering)
        {
            this.beforeRouting = beforeRouting;
            this.whileAnswering = whileAnswering;
        }

        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next)
        {
            return app =>
            {
                app.Use(async (context, nextStep) =>
                {
                    await this.beforeRouting();

                    context.Response.OnStarting(this.whileAnswering);

                    await nextStep(context);
                });

                next(app);
            };
        }
    }
}
