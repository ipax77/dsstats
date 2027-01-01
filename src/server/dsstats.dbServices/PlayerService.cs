using dsstats.db;
using dsstats.shared.Interfaces;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Hybrid;
using Microsoft.Extensions.Logging;

namespace dsstats.dbServices;

public partial class PlayerService(
    IDbContextFactory<DsstatsContext> contextFactory,
    IImportService importService,
    HybridCache cache,
    ILogger<PlayerService> logger) : IPlayerService
{
}
