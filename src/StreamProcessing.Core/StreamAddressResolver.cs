using System.Net;
using RabbitMQ.Stream.Client;

namespace StreamProcessing.Core
{
    public class StreamAddressResolver : IAddressResolver
    {
        private readonly string _host;

        public StreamAddressResolver(string host)
        {
            _host = host;
        }

        public bool Enabled => true;

        public EndPoint Resolve(string host, int port)
        {
            return new IPEndPoint(IPAddress.Parse(_host), port);
        }
    }
}
