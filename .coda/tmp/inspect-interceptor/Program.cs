using System.Reflection;

var efRelational = Assembly.Load("Microsoft.EntityFrameworkCore.Relational");
var interceptorType = efRelational.GetType("Microsoft.EntityFrameworkCore.Diagnostics.DbTransactionInterceptor")!;

foreach (var method in interceptorType.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance)
             .Where(m => m.Name.Contains("TransactionStarted"))
             .Select(m => m.ToString()))
{
    Console.WriteLine(method);
}

Console.WriteLine("---EventData---");
var eventData = efRelational.GetTypes().First(t => t.Name == "TransactionStartedEventData");
Console.WriteLine(eventData.FullName);
Console.WriteLine($"Namespace: {eventData.Namespace}");
