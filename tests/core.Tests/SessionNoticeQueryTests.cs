using core.infrastructure;
using core.infrastructure.Repositories;
using Microsoft.EntityFrameworkCore;
using core.infrastructure.Repositories.Sessions;

namespace core.Tests;

/// <summary>A consulta dos avisos da sessão em vídeo (docs/specs/sessao-em-video-e-chat.md, seção 10): prova que traduz para SQL, sem banco.</summary>
public class SessionNoticeQueryTests
{
    private static ReColocarmeContext Context()
        => new(new DbContextOptionsBuilder<ReColocarmeContext>().UseNpgsql("Host=localhost;Database=nao-existe;Username=x;Password=x").Options);

    [Fact]
    public void A_consulta_junta_compra_os_dois_perfis_e_a_sessao_e_so_pega_horario_confirmado_de_compra_ativa()
    {
        using var context = Context();

        var sql = new SessionNoticeRepository(context).Query(new DateTime(2026, 12, 17, 0, 0, 0), new DateTime(2026, 12, 19, 0, 0, 0)).ToQueryString();

        Assert.Contains("FROM \"Schedules\"", sql);
        Assert.Contains("JOIN \"ServicePurchases\"", sql);
        Assert.Equal(2, System.Text.RegularExpressions.Regex.Matches(sql, "LEFT JOIN \"Users\"").Count);    // o consultor e o talento (a tabela dos perfis se chama Users)
        Assert.Contains("\"Status\" = 2", sql);        // perfil inativo (excluído) não é avisado
        Assert.Contains("LEFT JOIN \"Sessions\"", sql);
        Assert.Contains("ORDER BY", sql);
        Assert.Contains("\"Status\" = 1", sql);          // horário confirmado
        Assert.Contains("\"Status\" = 0", sql);          // compra ativa
    }

    [Fact]
    public void A_consulta_dos_horarios_sem_toque_traduz_para_sql_e_so_pega_confirmado_de_compra_ativa_sem_sessao()
    {
        using var context = Context();

        var sql = new SessionRepository(context).UntouchedEndedQuery(new DateTime(2026, 12, 17, 3, 0, 0, DateTimeKind.Utc), new DateTime(2026, 12, 19, 3, 0, 0, DateTimeKind.Utc)).ToQueryString();

        Assert.Contains("FROM \"Schedules\"", sql);
        Assert.Contains("JOIN \"ServicePurchases\"", sql);
        Assert.Contains("NOT EXISTS", sql);              // nenhuma sessão para o horário
        Assert.Contains("\"Sessions\"", sql);
        Assert.Contains("ORDER BY", sql);
        Assert.Contains("\"Status\" = 1", sql);          // horário confirmado
        Assert.Contains("\"Status\" = 0", sql);          // compra ativa
    }

    [Fact]
    public void A_consulta_das_tratativas_a_mover_traduz_para_sql_e_so_olha_a_primeira_metade_do_funil_com_sessao_completada_e_fechada()
    {
        using var context = Context();

        var sql = new SessionRepository(context).TratativasToAdvanceQuery().ToQueryString();

        Assert.Contains("FROM \"Tratativas\"", sql);
        Assert.Contains("EXISTS", sql);
        Assert.Contains("\"Sessions\"", sql);
        Assert.Contains("\"ClosedAt\" IS NOT NULL", sql);
        Assert.Contains("\"ServicePurchaseId\" IS NOT NULL", sql);
    }
}
