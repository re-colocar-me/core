using core.infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.EntityFrameworkCore.Migrations.Internal;

namespace core.Tests;

/// <summary>
/// O modelo do <c>ReColocarmeContext</c> (as configurações em <c>core.infrastructure/Model</c>) tem de bater com o último snapshot das migrações. Se alguém mudar uma entidade ou uma configuração
/// sem gerar a migração, este teste falha antes de a diferença chegar ao banco de produção (as migrações são aplicadas à mão).
/// </summary>
public class ModelSnapshotTests
{
    [Fact]
    public void O_modelo_do_contexto_nao_tem_mudanca_pendente_em_relacao_ao_snapshot_das_migracoes()
    {
        var options = new DbContextOptionsBuilder<ReColocarmeContext>().UseNpgsql("Host=localhost;Database=x;Username=x;Password=x").Options;
        using var context = new ReColocarmeContext(options);

        var snapshot = context.GetService<IMigrationsAssembly>().ModelSnapshot;
        Assert.NotNull(snapshot);

        var snapshotModel = context.GetService<IModelRuntimeInitializer>().Initialize(snapshot!.Model);
        var current = context.GetService<IDesignTimeModel>().Model;
        var differ = context.GetService<IMigrationsModelDiffer>();

        var operations = differ.GetDifferences(snapshotModel.GetRelationalModel(), current.GetRelationalModel());

        Assert.True(operations.Count == 0, "Mudanças pendentes no modelo (falta uma migração): " + string.Join(", ", operations.Select(o => o.GetType().Name)));
    }
}
