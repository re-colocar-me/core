using core.domain;
using core.Services;
using Google.Protobuf.WellKnownTypes;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace core.Tests;

/// <summary>
/// O esqueleto das respostas gRPC (core/Services/GrpcSupport.cs): nenhum RPC lança para o cliente, e a falha do molde antigo
/// continua sendo <c>FailStatusCode</c> com a mensagem da exceção e sem <c>error.code</c>.
/// </summary>
public class GrpcSupportTests
{
    [Fact]
    public async Task Legacy_deixa_o_corpo_preencher_a_resposta_e_nao_mexe_no_sucesso()
    {
        var reply = await GrpcSupport.Legacy(async r =>
        {
            await Task.Yield();
            r.Statuscode = Constants.SuccessStatusCode;
            r.Data = Any.Pack(new StringValue { Value = "ok" });
        });

        Assert.Equal(Constants.SuccessStatusCode, reply.Statuscode);
        Assert.Equal("ok", reply.Data.Unpack<StringValue>().Value);
        Assert.Null(reply.Error);
    }

    [Fact]
    public async Task Legacy_transforma_a_excecao_de_regra_em_falha_com_a_mensagem_e_sem_codigo()
    {
        var reply = await GrpcSupport.Legacy(async _ =>
        {
            await Task.Yield();
            throw new InvalidOperationException("quebrou");
        });

        Assert.Equal(Constants.FailStatusCode, reply.Statuscode);
        Assert.Equal("quebrou", reply.Error.Message);
        Assert.Equal(0, reply.Error.Code);
    }

    [Fact]
    public async Task Legacy_sem_await_tambem_captura_a_excecao()
    {
        var reply = await GrpcSupport.Legacy(_ => throw new ArgumentException("sem await"));

        Assert.Equal(Constants.FailStatusCode, reply.Statuscode);
        Assert.Equal("sem await", reply.Error.Message);
    }

    [Fact]
    public async Task Legacy_com_return_no_meio_devolve_a_resposta_como_estava()
    {
        var reply = await GrpcSupport.Legacy(async r =>
        {
            r.Statuscode = 404;
            if (r.Statuscode == 404)
                return;
            await Task.Yield();
            r.Statuscode = Constants.SuccessStatusCode;
        });

        Assert.Equal(404, reply.Statuscode);
    }

    [Fact]
    public async Task Run_embrulha_o_resultado_e_marca_sucesso()
    {
        var reply = await GrpcSupport.Run(() => Task.FromResult(new StringValue { Value = "x" }), _ => throw new InvalidOperationException("não deveria cair aqui"));

        Assert.Equal(Constants.SuccessStatusCode, reply.Statuscode);
        Assert.Equal("x", reply.Data.Unpack<StringValue>().Value);
    }

    [Fact]
    public async Task Run_entrega_a_excecao_ao_mapeador_do_adaptador()
    {
        var reply = await GrpcSupport.Run<StringValue>(() => throw new KeyNotFoundException("sumiu"),
            ex => ex is KeyNotFoundException ? GrpcSupport.Failure(404, ex.Message) : GrpcSupport.LegacyFailure(ex));

        Assert.Equal(404, reply.Statuscode);
        Assert.Equal(404, reply.Error.Code);
        Assert.Equal("sumiu", reply.Error.Message);
    }

    [Fact]
    public async Task RunPacked_nao_embrulha_duas_vezes_o_Any()
    {
        var reply = await GrpcSupport.RunPacked(() => Task.FromResult(Any.Pack(new StringValue { Value = "p" })), _ => throw new InvalidOperationException());

        Assert.Equal("p", reply.Data.Unpack<StringValue>().Value);
    }

    [Theory]
    [InlineData("")]
    [InlineData("não é guid")]
    [InlineData("00000000-0000-0000-0000-000000000000")]
    public void ParseId_recusa_vazio_e_invalido_com_ArgumentException(string value)
    {
        var ex = Assert.Throws<ArgumentException>(() => GrpcSupport.ParseId(value, "profileId"));
        Assert.Equal("profileId inválido.", ex.Message);
    }

    [Fact]
    public void ParseId_aceita_um_guid_valido()
    {
        var id = Guid.NewGuid();
        Assert.Equal(id, GrpcSupport.ParseId(id.ToString(), "profileId"));
    }

    // ---- o que o cliente pode ler de uma falha (os BFFs repassam error.message à tela) ----

    [Theory]
    [InlineData(typeof(ArgumentException))]
    [InlineData(typeof(InvalidOperationException))]
    public async Task Legacy_repassa_o_texto_das_excecoes_que_o_dominio_escreve_para_a_pessoa(System.Type type)
    {
        var reply = await GrpcSupport.Legacy(_ => throw (Exception)Activator.CreateInstance(type, "Esta compra já foi cancelada e estornada.")!);

        Assert.Equal(Constants.FailStatusCode, reply.Statuscode);
        Assert.Equal("Esta compra já foi cancelada e estornada.", reply.Error.Message);
    }

    [Theory]
    [InlineData("System.FormatException", "Unrecognized Guid format.")]
    [InlineData("System.Exception", "23505: duplicate key value violates unique constraint \"IX_Connections\"")]
    [InlineData("System.Net.Http.HttpRequestException", "Response status code does not indicate success: 401 (Unauthorized).")]
    [InlineData("System.TimeoutException", "The operation has timed out.")]
    public async Task Legacy_troca_o_texto_tecnico_por_uma_mensagem_generica(string typeName, string technical)
    {
        var type = System.Type.GetType(typeName) ?? typeof(Exception).Assembly.GetType(typeName) ?? typeof(System.Net.Http.HttpClient).Assembly.GetType(typeName)!;
        var reply = await GrpcSupport.Legacy(_ => throw (Exception)Activator.CreateInstance(type, technical)!);

        Assert.Equal(Constants.FailStatusCode, reply.Statuscode);
        Assert.Equal(GrpcSupport.UnexpectedMessage, reply.Error.Message);
        Assert.DoesNotContain(technical, reply.Error.ToString());
        Assert.Equal(0, reply.Error.Code);
    }

    [Fact]
    public async Task Legacy_registra_a_falha_inesperada_com_o_nome_do_RPC_e_a_excecao()
    {
        var logger = new CapturingLogger();
        GrpcSupport.UseLogger(new CapturingLoggerFactory(logger));
        try
        {
            var original = new FormatException("Unrecognized Guid format. (segredo-do-teste)");
            await GrpcSupport.Legacy(_ => throw original, rpc: "MeuRpcDeTeste");

            var entry = Assert.Single(logger.Entries, e => e.Exception == original);
            Assert.Equal(LogLevel.Error, entry.Level);
            Assert.Contains("MeuRpcDeTeste", entry.Message);
        }
        finally
        {
            GrpcSupport.UseLogger(NullLoggerFactory.Instance);
        }
    }

    [Fact]
    public async Task Legacy_nao_registra_no_log_a_excecao_de_regra()
    {
        var logger = new CapturingLogger();
        GrpcSupport.UseLogger(new CapturingLoggerFactory(logger));
        try
        {
            var original = new ArgumentException("Compra não encontrada.");
            await GrpcSupport.Legacy(_ => throw original, rpc: "OutroRpcDeTeste");

            Assert.DoesNotContain(logger.Entries, e => e.Exception == original);
        }
        finally
        {
            GrpcSupport.UseLogger(NullLoggerFactory.Instance);
        }
    }

    [Fact]
    public void LegacyFailure_sem_tipo_de_regra_nunca_devolve_o_texto_original()
    {
        var failure = GrpcSupport.LegacyFailure(new KeyNotFoundException("The given key 'abc' was not present in the dictionary."));

        Assert.Equal(GrpcSupport.UnexpectedMessage, failure.Error.Message);
    }

    private sealed record LogEntry(LogLevel Level, string Message, Exception? Exception);

    private sealed class CapturingLogger : ILogger
    {
        public List<LogEntry> Entries { get; } = [];
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            lock (Entries) Entries.Add(new LogEntry(logLevel, formatter(state, exception), exception));
        }
    }

    private sealed class CapturingLoggerFactory(ILogger logger) : ILoggerFactory
    {
        public void AddProvider(ILoggerProvider provider) { }
        public ILogger CreateLogger(string categoryName) => logger;
        public void Dispose() { }
    }
}
