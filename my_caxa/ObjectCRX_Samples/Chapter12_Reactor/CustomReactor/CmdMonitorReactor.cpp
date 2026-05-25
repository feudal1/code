#include "StdAfx.h"
#include "CmdMonitorReactor.h"


# include <tchar.h>
//-----------------------------------------------------------------------------
CRX_IMPLEMENT_DYNAMIC(CCmdMonitorReactor, CRxEditorReactor)
	//-----------------------------------------------------------------------------

	CCmdMonitorReactor::CCmdMonitorReactor (const bool autoInitAndRelease) : CRxEditorReactor(), mbAutoInitAndRelease(autoInitAndRelease) 
	{
		if ( autoInitAndRelease ) {
			if ( crxedEditor )
				crxedEditor->addReactor (this) ;
			else
				mbAutoInitAndRelease =false ;
		}
}

//-----------------------------------------------------------------------------
CCmdMonitorReactor::~CCmdMonitorReactor () {
	Detach () ;
}

//-----------------------------------------------------------------------------
void CCmdMonitorReactor::Attach () {
	Detach () ;
	if ( !mbAutoInitAndRelease ) {
		if ( crxedEditor ) {
			crxedEditor->addReactor (this) ;
			mbAutoInitAndRelease =true ;
		}
	}
}

void CCmdMonitorReactor::Detach () {
	if ( mbAutoInitAndRelease ) {
		if ( crxedEditor ) {
			crxedEditor->removeReactor (this) ;
			mbAutoInitAndRelease =false ;
		}
	}
}

CRxEditor *CCmdMonitorReactor::Subject () const {
	return (crxedEditor) ;
}

bool CCmdMonitorReactor::IsAttached () const {
	return (mbAutoInitAndRelease) ;
}

// -----------------------------------------------------------------------------
void CCmdMonitorReactor::commandWillStart(const ACHAR * cmdStr)
{
	if(wcscmp(cmdStr, _T("CX_DFT_MMove"))==0 )
	{
		// 如果是MOVE，提示用户
		AfxMessageBox(_T("始执行MOVE命令。"));
	}

}

// -----------------------------------------------------------------------------
void CCmdMonitorReactor::commandEnded(const ACHAR * cmdStr)
{
	if(wcscmp(cmdStr, _T("CX_DFT_MMove"))==0 )
	{
		// 如果是MOVE，提示用户
		AfxMessageBox(_T("执行MOVE命令完毕。"));
	}
}

// -----------------------------------------------------------------------------
void CCmdMonitorReactor::commandCancelled(const ACHAR * cmdStr)
{
	if(wcscmp(cmdStr, _T("CX_DFT_MMove"))==0 )
	{
		// 如果是MOVE，提示用户
		AfxMessageBox(_T("MOVE命令取消。"));
	}
}

// -----------------------------------------------------------------------------
void CCmdMonitorReactor::unknownCommand(const CxCHAR* cmdStr, CRxDbVoidPtrArray *al)
{
	CString str;
	str.Format(_T("unknownCommand：%s"),cmdStr);
	// 如果是MOVE，提示用户
	AfxMessageBox(str);
}


