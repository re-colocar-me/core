using core.domain.Services;
using core.infrastructure;
using Microsoft.EntityFrameworkCore;
using Xunit;
using core.domain.Services.Profiles;

namespace core.Tests;

/// <summary>
/// A busca de pessoas por nome, no SQL que o Postgres recebe. O Postgres diferencia maiúsculas: a regra antiga (<c>Contains</c> puro) não achava o nome em minúsculas, e com a frase inteira não achava
/// o nome completo. Sem conexão: só o texto do SQL (o mesmo recurso de <see cref="ConsultantVisibilityTests"/>).
/// </summary>
public class ProfileSearchSqlTests
{
    private static ReColocarmeContext Context()
        => new(new DbContextOptionsBuilder<ReColocarmeContext>().UseNpgsql("Host=localhost;Database=nao-existe;Username=x;Password=x").Options);

    private static string Sql(string? text)
    {
        using var context = Context();
        return ProfileSearch.Apply(context.Profiles, text).ToQueryString();
    }

    [Fact]
    public void Cada_palavra_vira_uma_condicao_sem_diferenciar_maiusculas_no_primeiro_nome_ou_no_sobrenome()
    {
        var sql = Sql("Ana Lima");

        // O texto vai em minúsculas e a coluna é baixada na consulta, nas duas colunas de nome.
        Assert.Contains("@__lowerTerm_0_contains='%ana%'", sql);
        Assert.Contains("@__lowerTerm_1_contains='%lima%'", sql);
        Assert.Contains("lower(u.\"Name_FirstName\") LIKE @__lowerTerm_0_contains OR lower(u.\"Name_LastName\") LIKE @__lowerTerm_0_contains", sql);
        Assert.Contains("lower(u.\"Name_FirstName\") LIKE @__lowerTerm_1_contains OR lower(u.\"Name_LastName\") LIKE @__lowerTerm_1_contains", sql);
        // As palavras se combinam com AND: cada uma precisa casar. Nada da frase inteira nem da caixa original.
        Assert.Contains(") AND (", sql);
        Assert.DoesNotContain("%Ana%", sql);
        Assert.DoesNotContain("ana lima", sql);
    }

    [Fact]
    public void Uma_palavra_so_gera_uma_condicao()
    {
        var sql = Sql("ANA");

        Assert.Contains("@__lowerTerm_0_contains='%ana%'", sql);
        Assert.DoesNotContain("lowerTerm_1", sql);
        Assert.DoesNotContain(") AND (", sql);
    }

    [Fact]
    public void Sem_texto_nao_ha_filtro_de_nome_no_sql()
    {
        var sql = Sql("   ");

        Assert.DoesNotContain("lower(", sql);
        Assert.DoesNotContain("WHERE", sql);
    }

    [Fact]
    public void Os_curingas_do_texto_digitado_sao_escapados_e_nao_viram_busca_por_padrao()
    {
        var sql = Sql("50%_x");

        Assert.Contains(@"'%50\%\_x%'", sql);
    }

    [Fact]
    public void O_texto_digitado_vai_como_parametro_e_nao_concatenado_na_consulta()
    {
        var sql = Sql("x' OR 1=1 --");

        var query = sql[(sql.IndexOf("SELECT", StringComparison.Ordinal))..];
        Assert.DoesNotContain("1=1", query);
        Assert.DoesNotContain("x'", query);
    }
}
