using Microsoft.EntityFrameworkCore;

namespace FurpaMerkezApi.Infrastructure.Persistence.Mikro;

public sealed class MikroWriteDbContext(DbContextOptions<MikroWriteDbContext> options,
    Modules.Common.MikroWaitDiagnostics? waitDiagnostics = null)
    : MikroDbContext(options)
{
    internal Modules.Common.MikroWaitDiagnostics? WaitDiagnostics => waitDiagnostics;
}
