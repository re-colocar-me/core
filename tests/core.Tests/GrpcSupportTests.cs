using core.domain;
using core.Services;
using Google.Protobuf.WellKnownTypes;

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
    public async Task Legacy_transforma_a_excecao_em_falha_com_a_mensagem_e_sem_codigo()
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
            ex => ex is KeyNotFoundException ? GrpcSupport.Failure(404, ex.Message) : GrpcSupport.LegacyFailure(ex.Message));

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
}
