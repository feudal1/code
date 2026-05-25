#pragma once

#include "crxed.h"

CRX_DEFINE_NULL_CLSID(CCmdMonitorReactor)
class CCmdMonitorReactor :public CRxEditorReactor
{
 
public:
	CRX_DECLARE_DYNAMIC(CCmdMonitorReactor) ;

protected:
	//----- Auto initialization and release flag.
	bool mbAutoInitAndRelease ;

public:
	CCmdMonitorReactor (const bool autoInitAndRelease =true) ;
	virtual ~CCmdMonitorReactor () ;


	virtual void Attach () ;
	virtual void Detach () ;
	virtual CRxEditor *Subject () const ;
	virtual bool IsAttached () const ;

public:
	// -----------------------------------------------------------------------------
	virtual void commandWillStart(const CxCHAR * cmdStr);
public:
	// -----------------------------------------------------------------------------
	virtual void commandEnded(const CxCHAR* cmdStr);
public:
	// -----------------------------------------------------------------------------
	virtual void commandCancelled(const CxCHAR* cmdStr);
public:
	// -----------------------------------------------------------------------------
	virtual void unknownCommand  (const CxCHAR* cmdStr, CRxDbVoidPtrArray *al);
};

