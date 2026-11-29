using MeetingWeb.Data;
using MeetingWeb.Models;
using Microsoft.EntityFrameworkCore;

namespace MeetingWeb.Services
{
    public enum CommentStatus { Added, Deleted, Ignored, TooLong, NotFound, NotOwner }
    public record CommentResult(CommentStatus Status, int? CommentId = null);
    public record ReactionCounts(int Likes, int Dislikes);

    // Caller has already passed IMeetingAccessService for the meeting/comment.
    public interface IMeetingCommentService
    {
        Task<CommentResult> AddAsync(string userId, int meetingId, string? content, int? parentCommentId);
        Task<CommentResult> DeleteAsync(string? userId, int commentId);
        Task<ReactionCounts> ToggleReactionAsync(string userId, int commentId, bool isLike);
    }

    public class MeetingCommentService : IMeetingCommentService
    {
        private readonly ApplicationDbContext _context;

        public MeetingCommentService(ApplicationDbContext context)
        {
            _context = context;
        }

        public async Task<CommentResult> AddAsync(string userId, int meetingId, string? content, int? parentCommentId)
        {
            if (string.IsNullOrWhiteSpace(content)) return new CommentResult(CommentStatus.Ignored);
            if (content.Length > Comment.MaxContentLength)
            {
                return new CommentResult(CommentStatus.TooLong);
            }

            // A reply must belong to the same meeting; otherwise it could be attached to another tenant's thread.
            if (parentCommentId != null &&
                !await _context.Comments.AnyAsync(c => c.Id == parentCommentId && c.MeetingId == meetingId))
                return new CommentResult(CommentStatus.NotFound);

            var newComment = new Comment
            {
                MeetingId = meetingId,
                UserId = userId,
                Content = content,
                ParentCommentId = parentCommentId
            };

            _context.Comments.Add(newComment);
            await _context.SaveChangesAsync();

            return new CommentResult(CommentStatus.Added, newComment.Id);
        }

        public async Task<CommentResult> DeleteAsync(string? userId, int commentId)
        {
            var comment = await _context.Comments
                .Include(c => c.Replies)
                .FirstOrDefaultAsync(c => c.Id == commentId);

            if (comment == null) return new CommentResult(CommentStatus.NotFound);

            // Authorization: Ensure the requester owns the comment.
            if (comment.UserId != userId) return new CommentResult(CommentStatus.NotOwner);

            // Replies are loaded above and removed with the parent (reactions cascade in the database).
            _context.Comments.Remove(comment);
            await _context.SaveChangesAsync();

            return new CommentResult(CommentStatus.Deleted);
        }

        public async Task<ReactionCounts> ToggleReactionAsync(string userId, int commentId, bool isLike)
        {
            var existingReaction = await _context.CommentReactions
                .FirstOrDefaultAsync(r => r.CommentId == commentId && r.UserId == userId);

            if (existingReaction != null)
            {
                // Toggle off if the same reaction is clicked, else update the reaction type.
                if (existingReaction.IsLike == isLike)
                    _context.CommentReactions.Remove(existingReaction);
                else
                    existingReaction.IsLike = isLike;
            }
            else
            {
                _context.CommentReactions.Add(new CommentReaction { CommentId = commentId, UserId = userId, IsLike = isLike });
            }

            try
            {
                await _context.SaveChangesAsync();
            }
            catch (DbUpdateException)
            {
                // A double click raced with itself; the database kept one reaction, so just report the current counts.
                _context.ChangeTracker.Clear();
            }

            var likes = await _context.CommentReactions.CountAsync(r => r.CommentId == commentId && r.IsLike);
            var dislikes = await _context.CommentReactions.CountAsync(r => r.CommentId == commentId && !r.IsLike);

            return new ReactionCounts(likes, dislikes);
        }
    }
}
