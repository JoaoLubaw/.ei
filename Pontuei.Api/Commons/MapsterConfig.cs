using Mapster;
using Pontuei.Shared.Dtos.Objects;
using Pontuei.Api.Commons;
using Pontuei.Api.Models;

namespace Pontuei.Api.Common;

public static class MapsterConfig
{
    public static void RegisterMappings()
    {
        TypeAdapterConfig<Configuration, ConfigurationDto>.NewConfig();
        TypeAdapterConfig<Notification, NotificationDto>.NewConfig()
            .Map(dest => dest.NotificationCreatedAt, src => src.CreationTime);
        TypeAdapterConfig<Transaction, TransactionDto>.NewConfig();
        TypeAdapterConfig<TransactionMedia, TransactionMediaDto>.NewConfig();
        TypeAdapterConfig<User, UserDto>.NewConfig();
        TypeAdapterConfig<LoyaltyProgram, LoyaltyProgramDto>.NewConfig();

        TypeAdapterConfig<UserLoyaltyProgram, UserLoyaltyProgramDto>.NewConfig()
        .Map(dest => dest.LoyaltyProgram, src => src.LoyaltyProgram.Adapt<LoyaltyProgramDto>());

        TypeAdapterConfig<Transaction, TransactionDetailResponseDto>.NewConfig()
            .Map(dest => dest.Medias, src => src.TransactionMedias)
            .Map(dest => dest.MediaAvailableUntil, src => MediaRetention.AvailableUntil(src))
            .Map(dest => dest.MediaPurgedAt, src => src.TransactionMediaPurgedAt);

        TypeAdapterConfig.GlobalSettings.Default.MaxDepth(10);
        TypeAdapterConfig.GlobalSettings.Default.PreserveReference(true);
        TypeAdapterConfig.GlobalSettings.Scan(typeof(DbVersion).Assembly);
    }
}