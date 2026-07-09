using System;
using ConsumerVtcdFreq.Consumer;
using ConsumerVtcdFreq.Publication;
using ConsumerVtcdFreq.Shared;

namespace ConsumerVtcdFreq
{
    class Program
    {
        static void Main(string[] args)
        {
            Console.WriteLine("=== BDED System Starting ===");

            try
            {
                ConfigLoader.Load("config.json");
                PostgresWriter.Initialize();

                AmqpConsumerVolt.Run();
            }
            catch (Exception ex)
            {
                Console.WriteLine("Erro fatal:");
                Console.WriteLine(ex.Message);
                Console.WriteLine(ex.StackTrace);
            }

            Console.WriteLine("=== BDED System Finished ===");
        }
    }
}
