namespace Pontuei.Api.Interfaces.Jobs;

public interface IMediaRetentionJob
{
    Task ExecuteAsync(CancellationToken cancellationToken);
}
