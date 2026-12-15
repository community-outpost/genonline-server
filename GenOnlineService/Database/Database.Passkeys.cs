/*
**    GeneralsOnline Game Services - Backend Services for Command & Conquer Generals Online: Zero Hour
**    Copyright (C) 2025  GeneralsOnline Development Team
**
**    This program is free software: you can redistribute it and/or modify
**    it under the terms of the GNU Affero General Public License as
**    published by the Free Software Foundation, either version 3 of the
**    License, or (at your option) any later version.
**
**    This program is distributed in the hope that it will be useful,
**    but WITHOUT ANY WARRANTY; without even the implied warranty of
**    MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE.  See the
**    GNU Affero General Public License for more details.
**
**    You should have received a copy of the GNU Affero General Public License
**    along with this program.  If not, see <https://www.gnu.org/licenses/>.
*/

using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

// A WebAuthn credential of an account. The credential id is unique across accounts, as the authenticator names it.
public class UserPasskey
{
	public const int CredentialIdMaxLength = 1024;
	public const int NameMaxLength = 64;

	public Int64 ID { get; set; }
	public Int64 UserID { get; set; }
	public byte[] CredentialId { get; set; } = [];
	public byte[] PublicKey { get; set; } = [];
	public string Name { get; set; } = String.Empty;
	public DateTime CreatedAt { get; set; }
	public Int64 SignCount { get; set; }
	// comma separated, as the authenticator reports them
	public string Transports { get; set; } = String.Empty;
	public bool IsUserVerified { get; set; }
	public bool IsBackupEligible { get; set; }
	public bool IsBackedUp { get; set; }
	public byte[] AttestationObject { get; set; } = [];
	public byte[] ClientDataJson { get; set; } = [];
}

public class UserPasskeyConfiguration : IEntityTypeConfiguration<UserPasskey>
{
	public void Configure(EntityTypeBuilder<UserPasskey> builder)
	{
		builder.ToTable("user_passkeys");

		builder.HasKey(e => e.ID);
		builder.HasIndex(e => e.UserID).HasDatabaseName("ix_user_passkeys_user_id");
		builder.HasIndex(e => e.CredentialId).IsUnique().HasDatabaseName("ux_user_passkeys_credential_id");

		builder.Property(e => e.ID).HasColumnName("id").ValueGeneratedOnAdd();
		builder.Property(e => e.UserID).HasColumnName("user_id");
		// bounded: set when the model also ran on MySQL, which indexes only a bounded column
		builder.Property(e => e.CredentialId).HasColumnName("credential_id").HasMaxLength(UserPasskey.CredentialIdMaxLength);
		builder.Property(e => e.PublicKey).HasColumnName("public_key");
		builder.Property(e => e.Name).HasColumnName("name").HasMaxLength(UserPasskey.NameMaxLength);
		builder.Property(e => e.CreatedAt).HasColumnName("created_at");
		builder.Property(e => e.SignCount).HasColumnName("sign_count");
		builder.Property(e => e.Transports).HasColumnName("transports").HasMaxLength(128);
		builder.Property(e => e.IsUserVerified).HasColumnName("is_user_verified");
		builder.Property(e => e.IsBackupEligible).HasColumnName("is_backup_eligible");
		builder.Property(e => e.IsBackedUp).HasColumnName("is_backed_up");
		builder.Property(e => e.AttestationObject).HasColumnName("attestation_object");
		builder.Property(e => e.ClientDataJson).HasColumnName("client_data_json");
	}
}
