using System.Threading.Channels;

namespace LinguaReadApi.Services
{
    public record WordLinkingRequest(int TextId, string Content, int LanguageId, Guid UserId);

    public class WordLinkingChannel
    {
        // Pilot imports commit the processing status first. These bounded hints
        // wake the worker, which can always recover missing hints from PostgreSQL.
        private readonly Channel<WordLinkingRequest> _channel;
        public WordLinkingChannel(Authorization.AccountRuntime? runtime = null)
        {
            _channel = runtime?.IsNewMode == true
                ? Channel.CreateBounded<WordLinkingRequest>(new BoundedChannelOptions(32)
                    { FullMode = BoundedChannelFullMode.DropWrite, SingleReader = true })
                : Channel.CreateUnbounded<WordLinkingRequest>();
        }

        public ChannelWriter<WordLinkingRequest> Writer => _channel.Writer;
        public ChannelReader<WordLinkingRequest> Reader => _channel.Reader;
    }
}
