using core.domain;
using Google.Protobuf;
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
        /// O molde antigo do projeto: qualquer exceção vira <c>FailStatusCode</c> com a mensagem da exceção (sem <c>Code</c>). O corpo preenche <c>reply</c>; um <c>return;</c> no meio
        /// devolve a resposta como ela estiver. Os adaptadores novos usam <see cref="Run{T}"/>/<see cref="RunPacked"/> e mapeiam as exceções por conta própria.
        /// </summary>
        public static async Task<defaultReply> Legacy(Func<defaultReply, Task> body)
        {
            var reply = new defaultReply();
            try
            {
                await body(reply);
            }
            catch (Exception e)
            {
                reply.Statuscode = Constants.FailStatusCode;
                reply.Error = new error { Message = e.Message };
            }
            return reply;
        }

        /// <summary>O mesmo molde antigo para corpo sem <c>await</c>.</summary>
        public static Task<defaultReply> Legacy(Action<defaultReply> body)
            => Legacy(reply =>
            {
                body(reply);
                return Task.CompletedTask;
            });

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

        /// <summary>A falha do molde antigo: <c>FailStatusCode</c> com a mensagem da exceção e sem <c>error.code</c>. Quem a usa devolve ao cliente o texto da exceção, qualquer que seja.</summary>
        public static defaultReply LegacyFailure(string message)
            => new() { Statuscode = Constants.FailStatusCode, Error = new error { Message = message } };

        /// <summary>Identificador obrigatório: um GUID que não seja vazio. Lança <see cref="ArgumentException"/>, que os adaptadores mapeiam para 400.</summary>
        public static Guid ParseId(string value, string name)
            => Guid.TryParse(value, out var id) && id != Guid.Empty ? id : throw new ArgumentException($"{name} inválido.");
    }
}
