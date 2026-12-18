using core.infrastructure;
using core.infrastructure.Repositories;
using Microsoft.EntityFrameworkCore;
using core.infrastructure.Repositories.Showcase;

namespace core.Tests;

/// <summary>O SQL da leitura dos campos publicáveis da vitrine (docs/specs/divulgacao-linkedin-consultor.md, 6.5): o que entra, o que fica de fora e que o preço nem é lido.</summary>
public class ShowcasePageRepositoryTests
{
    private static readonly Guid Consultant = Guid.Parse("cccccccc-0000-0000-0000-000000000001");

    private static ShowcasePageRepository Repository(out ReColocarmeContext context)
    {
        context = new ReColocarmeContext(new DbContextOptionsBuilder<ReColocarmeContext>().UseNpgsql("Host=localhost;Database=nao-existe;Username=x;Password=x").Options);
        return new ShowcasePageRepository(context);
    }

    [Fact]
    public void Os_servicos_so_ativos_e_que_nao_sao_de_sistema_e_o_preco_nao_e_lido()
    {
        var sql = Repository(out var context).OfferingsQuery(Consultant).ToQueryString();
        using var _ = context;

        Assert.Contains("\"IsActive\"", sql);
        Assert.Contains("\"IsSystem\"", sql);
        Assert.DoesNotContain("PriceInLemonCoins", sql);
        Assert.DoesNotContain("Price", sql);
    }

    [Fact]
    public void O_perfil_vem_pelo_consultor_e_marca_a_conta_saindo_pelo_pedido_ou_pela_conclusao_da_exclusao()
    {
        var sql = Repository(out var context).ConsultantQuery(Consultant).ToQueryString();
        using var _ = context;

        Assert.Contains("FROM \"Consultants\"", sql);
        Assert.Contains("JOIN \"Users\"", sql);
        Assert.Contains("\"DeletionRequestedAt\" IS NOT NULL", sql);
        Assert.Contains("\"DeletionCompletedAt\" IS NOT NULL", sql);
        Assert.DoesNotContain("Email", sql);
        Assert.DoesNotContain("BirthDate", sql);
        Assert.DoesNotContain("Telephone", sql);
    }

    [Fact]
    public void As_especialidades_sao_as_skills_do_consultor()
    {
        var sql = Repository(out var context).SkillsQuery(Consultant).ToQueryString();
        using var _ = context;

        Assert.Contains("\"ConsultantSkills\"", sql);
    }
}
