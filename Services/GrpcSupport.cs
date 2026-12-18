using core.domain;
using Google.Protobuf;
using System.Runtime.CompilerServices;
using Microsoft.Extensions.Logging.Abstractions;
using Any = Google.Protobuf.WellKnownTypes.Any;

namespace core.Services
{
    /// <summary>
    /// O que todos os adaptadores gRPC do core têm em comum: a resposta <c>defaultReply</c> (sucesso ou falha com <c>statuscode</c>) e a leitura de identificadores.
    /// Nenhum RPC deixa uma exceção chegar ao cliente: ela vira falha na resposta. <b>Cada adaptador decide só o mapeamento das suas exceções</b> (qual código, qual mensagem);
    /// o esqueleto (try/catch, sucesso, falha) mora aqui, para que a regra de "o que o cliente pode ver de um erro inesperado" tenha um lugar só para ser mudada.
    /// </summary>
    public static class GrpcSupport
    {
        /// <summary>
        /// O molde antigo do projeto: o corpo preenche <c>reply</c>; um <c>return;</c> no meio devolve a resposta como ela estiver. Qualquer exceção vira <c>FailStatusCode</c> sem
        /// <c>error.code</c>, e o texto que o cliente recebe segue <see cref="LegacyFailure(Exception, string)"/>. Os adaptadores novos usam <see cref="Run{T}"/>/<see cref="RunPacked"/>
        /// e mapeiam as exceções por conta própria.
        /// </summary>
        public static async Task<defaultReply> Legacy(Func<defaultReply, Task> body, [CallerMemberName] string rpc = "")
        {
            var reply = new defaultReply();
            try
            {
                await body(reply);
            }
            catch (Exception e)
            {
                var failure = LegacyFailure(e, rpc);
                reply.Statuscode = failure.Statuscode;
                reply.Error = failure.Error;
            }
            return reply;
        }

        /// <summary>O mesmo molde antigo para corpo sem <c>await</c>.</summary>
        public static Task<defaultReply> Legacy(Action<defaultReply> body, [CallerMemberName] string rpc = "")
            => Legacy(reply =>
            {
                body(reply);
                return Task.CompletedTask;
            }, rpc);

        /// <summary>Executa a ação e embrulha o resultado em <c>Data</c>; qualquer exceção passa por <paramref name="onError"/>, que devolve a resposta de falha.</summary>
        public static async Task<defaultReply> Run<T>(Func<Task<T>> action, Func<Exception, defaultReply> onError) where T : IMessage
        {
            try
            {
                return new defaultReply { Data = Any.Pack(await action()), Statuscode = Constants.SuccessStatusCode };
            }
            catch (Exception ex)
            {
                return onError(ex);
            }
        }

        /// <summary>Como <see cref="Run{T}"/>, para quem já devolve o <c>Any</c> pronto.</summary>
        public static async Task<defaultReply> RunPacked(Func<Task<Any>> action, Func<Exception, defaultReply> onError)
        {
            try
            {
                return new defaultReply { Data = await action(), Statuscode = Constants.SuccessStatusCode };
            }
            catch (Exception ex)
            {
                return onError(ex);
            }
        }

        /// <summary>Falha com código e mensagem (o código vai no <c>statuscode</c> e em <c>error.code</c>).</summary>
        public static defaultReply Failure(int code, string message)
            => new() { Statuscode = code, Error = new error { Code = code, Message = message } };

        /// <summary>O que o cliente lê de uma falha inesperada: nada técnico. O detalhe fica no log do core.</summary>
        public const string UnexpectedMessage = "Não foi possível concluir agora. Tente de novo em instantes.";

        private static ILogger _logger = NullLogger.Instance;

        /// <summary>Liga o log das falhas inesperadas (chamado uma vez na partida). Sem isso a falha ainda vira resposta genérica, só não é registrada.</summary>
        public static void UseLogger(ILoggerFactory factory) => _logger = factory.CreateLogger("core.Services.GrpcSupport");

        /// <summary>
        /// A falha do molde antigo (<c>FailStatusCode</c>, sem <c>error.code</c>). <b>Só <see cref="ArgumentException"/> e <see cref="InvalidOperationException"/> levam o próprio texto ao cliente</b>:
        /// são as exceções que o domínio lança com uma frase em português escrita para a pessoa ("Esta compra já foi cancelada e estornada."). Qualquer outra (leitura de GUID ou hora,
        /// Entity Framework, banco, Hermes) vira <see cref="UnexpectedMessage"/> e vai inteira para o log, porque o texto dela é técnico e os BFFs o repassam à tela.
        /// </summary>
        public static defaultReply LegacyFailure(Exception ex, string rpc = "")
        {
            if (ex is ArgumentException or InvalidOperationException)
                return new defaultReply { Statuscode = Constants.FailStatusCode, Error = new error { Message = ex.Message } };

            _logger.LogError(ex, "Falha inesperada no RPC {Rpc} do core.", string.IsNullOrEmpty(rpc) ? "(desconhecido)" : rpc);
            return new defaultReply { Statuscode = Constants.FailStatusCode, Error = new error { Message = UnexpectedMessage } };
        }

        /// <summary>Identificador obrigatório: um GUID que não seja vazio. Lança <see cref="ArgumentException"/>, que os adaptadores mapeiam para 400.</summary>
        public static Guid ParseId(string value, string name)
            => Guid.TryParse(value, out var id) && id != Guid.Empty ? id : throw new ArgumentException($"{name} inválido.");
    }
}
